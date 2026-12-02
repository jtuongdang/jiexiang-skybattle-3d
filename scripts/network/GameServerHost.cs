using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Godot;
using SkyBattle3D.Combat;
using SkyBattle3D.Domination;
using SkyBattle3D.Endless;
using SkyBattle3D.World;

namespace SkyBattle3D.Network;

internal sealed class GameServerHost(DedicatedServerNode node) : IDisposable
{
    private readonly DedicatedServerNode _node = node;
    private readonly SessionManager _sessions = new();
    private readonly NetworkGateway _network = new();
    private readonly SharedResourceCache _resources = new();
    private AzureServerOperations? _operations;
    private RoomControl? _roomControl;
    private PosixSignalRegistration? _shutdownSignal;
    private volatile bool _shutdownRequested;
    private float _autoQuitTimer = -1.0f;
    private bool _titanclawEnabled;
    private float? _customSupplyDuration;
    private float? _customSupplyCooldown;
    private bool _duplicateResultTestFlag;
    private bool _started;
    private Task<bool>? _roomHeartbeat;
    private string? _roomPublicHost;
    private int _roomPublicPort;
    private ulong _nextRoomHeartbeat;
    private bool _heartbeatFailed;

    internal int LockedConfigVersion => _sessions.Active?.LockedConfigVersion ?? 1;

    internal void Start()
    {
        var combat = _node.GetNode<CombatSimulation>("../CombatSimulation");
        var domination = _node.GetNode<DominationSimulation>("../DominationSimulation");
        var endless = _node.GetNodeOrNull<EndlessAirspaceSimulation>("../EndlessAirspaceSimulation");
        if (endless == null)
        {
            endless = new EndlessAirspaceSimulation { Name = "EndlessAirspaceSimulation" };
            _node.GetParent().AddChild(endless);
        }

        string[] args = OS.GetCmdlineUserArgs().Concat(OS.GetCmdlineArgs()).ToArray();
        if (BattleMaps.OrbitalRequested(args))
        {
            GD.PrintErr("[SERVER] The Orbital map has been retired from the dedicated server.");
            _node.GetTree().Quit(2);
            return;
        }
        ParseCommandLineArgs(args);
        if (_node.SessionMode == ServerSessionMode.OpenSurvival &&
            _node.GetNodeOrNull<AzureCoastWorld>("../AzureCoastWorld")?.IsWorldReady != true)
        {
            GD.PrintErr("[SERVER] Open World Survival requires a ready Azure Coast collision world.");
            _node.GetTree().Quit(2);
            return;
        }
        _operations = AzureServerOperations.FromEnvironment(message => GD.Print(message), Time.GetTicksMsec());
        if (_node.SessionMode == ServerSessionMode.Elimination)
        {
            string controlDirectory = System.Environment.GetEnvironmentVariable("SKYBATTLE_ROOM_CONTROL_DIR") ?? "/run/skybattle-elimination";
            if (!Directory.Exists(controlDirectory))
            {
                GD.PrintErr("[SERVER ERROR] Create the private room control directory and set SKYBATTLE_ROOM_CONTROL_DIR.");
                _node.GetTree().Quit(2);
                return;
            }
            try { _roomControl = new RoomControl(controlDirectory); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                GD.PrintErr($"[ROOM CONTROL] {exception.Message}");
                _node.GetTree().Quit(2);
                return;
            }
        }
        if ((_operations != null || _roomControl != null) && OperatingSystem.IsLinux())
        {
            _shutdownSignal = PosixSignalRegistration.Create(PosixSignal.SIGTERM, signal =>
            {
                signal.Cancel = true;
                _shutdownRequested = true;
            });
        }

        SurvivalTuning? survivalTuning = null;
        string? survivalConfigPath = null;
        if (_node.SessionMode == ServerSessionMode.OpenSurvival)
        {
            try
            {
                survivalConfigPath = System.Environment.GetEnvironmentVariable(SurvivalTuning.EnvironmentKey);
                survivalTuning = new SurvivalTuning();
                if (!string.IsNullOrWhiteSpace(survivalConfigPath))
                {
                    try { survivalTuning = SurvivalTuning.Parse(File.ReadAllText(survivalConfigPath)); }
                    catch (FileNotFoundException) { }
                }
            }
            catch (Exception configError) when (configError is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                GD.PrintErr($"[SERVER] Invalid Open World Survival configuration: {configError.Message}");
                _node.GetTree().Quit(2);
                return;
            }
        }

        _roomPublicHost = System.Environment.GetEnvironmentVariable("SKYBATTLE_ROOM_PUBLIC_HOST")?.Trim();
        if (_node.SessionMode == ServerSessionMode.Elimination || BackendEconomyClient.IsBackendDisabledByCli() ||
            string.IsNullOrWhiteSpace(_roomPublicHost)) _roomPublicHost = null;
        if (_roomPublicHost != null)
        {
            if (Uri.CheckHostName(_roomPublicHost) == UriHostNameType.Unknown)
            {
                GD.PrintErr("[MATCHMAKING] SKYBATTLE_ROOM_PUBLIC_HOST must be a hostname or IP address.");
                _node.GetTree().Quit(2);
                return;
            }
            _node.PublicRoomId = Guid.NewGuid().ToString("N");
            _roomPublicPort = int.TryParse(System.Environment.GetEnvironmentVariable("SKYBATTLE_ROOM_PUBLIC_PORT"), out int port)
                && port is >= 1024 and <= 65535 ? port : _node.Port;
        }

        var session = _sessions.Open(_node, _network, _resources, combat, domination, endless, _operations,
            _titanclawEnabled, _customSupplyDuration, _customSupplyCooldown, _duplicateResultTestFlag, survivalTuning);
        int handshakeSlots = _node.SessionMode == ServerSessionMode.OpenSurvival ? 40 : 8;
        Error error = _network.Bind(_node.BindAddress, _node.Port, Mathf.Max(32, _node.MaxHumanSlots + handshakeSlots));
        if (error != Error.Ok)
        {
            GD.PrintErr($"[SERVER ERROR] Failed to bind ENet UDP socket on {_node.BindAddress}:{_node.Port} (err={error})");
            _node.GetTree().Quit(2);
            return;
        }

        LogReady();
        if (!string.IsNullOrWhiteSpace(survivalConfigPath))
            session.EnableSurvivalMapControl(Path.GetDirectoryName(Path.GetFullPath(survivalConfigPath))!);
        session.Start();
        _started = true;
    }

    internal void Tick(double delta)
    {
        if (_shutdownRequested)
        {
            _node.GetTree().Quit(0);
            return;
        }
        if (!_started || _sessions.Active is not { } session) return;
        session.Tick((float)delta, _roomControl);
        PublishRoom(session);

        if (_autoQuitTimer > 0.0f)
        {
            _autoQuitTimer -= (float)delta;
            if (_autoQuitTimer <= 0.0f)
            {
                GD.Print("[SERVER] Auto-quit timer elapsed. Shutting down cleanly.");
                session.EmitMetricsSummary("FINAL");
                _node.GetTree().Quit(0);
            }
        }
    }

    private void PublishRoom(MatchSession session)
    {
        if (_roomPublicHost == null) return;
        if (_roomHeartbeat is { } previous)
        {
            if (!previous.IsCompleted) return;
            _roomHeartbeat = null;
            bool failed = !previous.IsCompletedSuccessfully || !previous.Result;
            if (failed && !_heartbeatFailed) GD.PushWarning("[MATCHMAKING] Room heartbeat was not accepted.");
            _heartbeatFailed = failed;
        }

        ulong now = Time.GetTicksMsec();
        if (now < _nextRoomHeartbeat) return;
        _nextRoomHeartbeat = now + 2500;
        _roomHeartbeat = BackendEconomyClient.PublishRoomHeartbeatAsync(_node.PublicRoomId!, _node.SessionMode,
            _roomPublicHost, _roomPublicPort, _node.MaxHumanSlots, session.RoomMatchId, session.RoomAcceptingPlayers,
            session.RoomOccupants(false), session.RoomOccupants(true));
    }

    public void Dispose()
    {
        _started = false;
        _shutdownSignal?.Dispose();
        _roomControl?.Dispose();
        _sessions.Dispose();
        _network.Dispose();
    }

    private void LogReady()
    {
        if (_node.SessionMode == ServerSessionMode.EndlessAirspace)
        {
            GD.Print(
                $"[SERVER READY] Mode=EndlessAirspace | UDP {_node.BindAddress}:{_node.Port} | protocol={NetProtocol.CurrentVersion} | " +
                $"maxPlayers={_node.MaxHumanSlots} | patrolBots={(_node.BotFillEnabled ? _node.EndlessPatrolBotCount : 0)} | " +
                $"distantThrottle={_node.EnableDistantEntityThrottle} ({_node.DistantEntityRangeMeters:F0}m)");
        }
        else if (_node.SessionMode == ServerSessionMode.Elimination)
        {
            GD.Print($"[SERVER READY] Mode=Elimination | UDP {_node.BindAddress}:{_node.Port} | Awaiting room creation");
        }
        else
        {
            GD.Print($"[SERVER READY] Mode={_node.SessionMode} | Map={BattleMaps.Code(_node.SessionMode == ServerSessionMode.OpenSurvival ? BattleMapId.AzureCoast : BattleMapId.Archipelago)} | Listening on UDP {_node.BindAddress}:{_node.Port} | protocol={BattleMaps.Protocol(_node.SessionMode)} | maxPlayers={_node.MaxHumanSlots} | botFill={_node.BotFillEnabled} | duration={_node.CustomMatchDurationSeconds:F0}s");
        }
    }

    private void ParseCommandLineArgs(string[] args)
    {
        bool portExplicitlySet = _node.Port != NetProtocol.DefaultPort;
        bool maxPlayersExplicitlySet = false;

        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--bind" && i + 1 < args.Length)
            {
                _node.BindAddress = args[++i];
            }
            else if (args[i] == "--port" && i + 1 < args.Length && int.TryParse(args[i + 1], out int p))
            {
                _node.Port = p;
                portExplicitlySet = true;
                i++;
            }
            else if (args[i] == "--enable-titanclaw")
            {
                _titanclawEnabled = true;
            }
            else if (args[i] == "--endless")
            {
                _node.SessionMode = ServerSessionMode.EndlessAirspace;
            }
            else if (args[i] == "--mode" && i + 1 < args.Length)
            {
                string modeArg = args[++i].Trim().ToLowerInvariant();
                _node.SessionMode = modeArg switch
                {
                    "carrier" => ServerSessionMode.CarrierBattle,
                    "endless" or "endless_airspace" => ServerSessionMode.EndlessAirspace,
                    "elimination" => ServerSessionMode.Elimination,
                    "open-survival" => ServerSessionMode.OpenSurvival,
                    _ => ServerSessionMode.Domination
                };
            }
            else if (args[i] == "--max-players" && i + 1 < args.Length && int.TryParse(args[i + 1], out int mp))
            {
                _node.MaxHumanSlots = Mathf.Clamp(mp, 2, SurvivalRoomCapacity.Maximum);
                maxPlayersExplicitlySet = true;
                i++;
            }
            else if (args[i] == "--endless-bots" && i + 1 < args.Length && int.TryParse(args[i + 1], out int eb))
            {
                _node.EndlessPatrolBotCount = Mathf.Clamp(eb, 0, 16);
                i++;
            }
            else if (args[i] == "--supply-duration" && i + 1 < args.Length &&
                     float.TryParse(args[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out float sd))
            {
                _customSupplyDuration = sd;
                i++;
            }
            else if (args[i] == "--supply-cooldown" && i + 1 < args.Length &&
                     float.TryParse(args[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out float sc))
            {
                _customSupplyCooldown = sc;
                i++;
            }
            else if (args[i] == "--distant-throttle")
            {
                _node.EnableDistantEntityThrottle = true;
            }
            else if (args[i] == "--no-distant-throttle")
            {
                _node.EnableDistantEntityThrottle = false;
            }
            else if (args[i] == "--distant-range" && i + 1 < args.Length &&
                     float.TryParse(args[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out float dr))
            {
                _node.DistantEntityRangeMeters = Mathf.Clamp(dr, 300.0f, 5000.0f);
                i++;
            }
            else if (args[i] == "--metrics-interval" && i + 1 < args.Length &&
                     float.TryParse(args[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out float mi))
            {
                _node.MetricsLogIntervalSeconds = Mathf.Max(0.0f, mi);
                i++;
            }
            else if (args[i] == "--match-duration" && i + 1 < args.Length &&
                     float.TryParse(args[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out float dur))
            {
                _node.CustomMatchDurationSeconds = dur;
                i++;
            }
            else if (args[i] == "--no-bots")
            {
                _node.BotFillEnabled = false;
            }
            else if (args[i] == "--bot-fill")
            {
                _node.BotFillEnabled = true;
            }
            else if (args[i] == "--auto-quit-seconds" && i + 1 < args.Length &&
                     float.TryParse(args[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out float q))
            {
                _autoQuitTimer = q;
                i++;
            }
            else if (args[i] == "--duplicate-result-test")
            {
                _duplicateResultTestFlag = true;
            }
        }

        if (_node.SessionMode != ServerSessionMode.OpenSurvival)
            _node.MaxHumanSlots = Math.Min(_node.MaxHumanSlots, 64);

        if (_node.SessionMode == ServerSessionMode.EndlessAirspace)
        {
            if (!portExplicitlySet) _node.Port = NetProtocol.DefaultEndlessPort;
            if (!maxPlayersExplicitlySet) _node.MaxHumanSlots = NetProtocol.DefaultEndlessMaxPlayers;
        }
        else if (_node.SessionMode == ServerSessionMode.OpenSurvival)
        {
            if (!portExplicitlySet) _node.Port = SurvivalProtocol.Port;
            _node.MaxHumanSlots = maxPlayersExplicitlySet
                ? Math.Min(_node.MaxHumanSlots, SurvivalProtocol.MaxPilots) : SurvivalRoomCapacity.Default;
            _node.BotFillEnabled = false;
            _titanclawEnabled = false;
        }
        else if (_node.SessionMode == ServerSessionMode.CarrierBattle && !portExplicitlySet) _node.Port = NetProtocol.CarrierPort;
        else if (_node.SessionMode == ServerSessionMode.Elimination && !portExplicitlySet)
        {
            _node.Port = NetProtocol.DefaultEliminationPort;
        }
    }

}
