using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Godot;
using SkyBattle3D.Combat;
using SkyBattle3D.Domination;
using SkyBattle3D.Endless;
using SkyBattle3D.Flight;
using SkyBattle3D.World;

namespace SkyBattle3D.Network;

/// <summary>
/// Headless ENet Dedicated Server for SkyBattle 3D supporting:
/// 1. Domination 4v4 (default mode, 100% V1 wire-compatible with Azure UDP 7777)
/// 2. Endless Airspace (--mode endless / --endless, persistent multi-zone session with Supply Drop events,
///    24+ player slots, patrol bots, live server tick/bandwidth metrics, and optional distant-entity throttling).
/// </summary>
public partial class DedicatedServerNode : Node
{
    private int _rocketCatalogVersion;
    private sealed class RoomSlot
    {
        public int SlotIndex { get; init; }
        public int TeamId { get; set; }
        public bool IsDedicatedBotSlot { get; init; }
        public int ActorId => 10 + SlotIndex;

        public ENetPacketPeer? Peer;
        public ServerPlayerAircraft? HumanAircraft;
        public BotAircraft? BotAircraft;
        public string Callsign = string.Empty;
        public string SessionToken = string.Empty;

        public bool UsesApexAppearance;
        public bool UsesKittyAppearance;
        public AircraftClassId ApprovedClass = AircraftClassId.FalconX;
        public string PlayerAccountToken = string.Empty;
        public string? VerifiedPlayerId;

        public bool HasHuman => Peer != null && HumanAircraft != null;
        public bool HasBot => BotAircraft != null;
    }

    [Export] public string BindAddress { get; set; } = NetProtocol.DefaultHost;
    [Export] public int Port { get; set; } = NetProtocol.DefaultPort;
    [Export] public ServerSessionMode SessionMode { get; set; } = ServerSessionMode.Domination;
    [Export] public bool BotFillEnabled { get; set; } = true;
    [Export] public float CustomMatchDurationSeconds { get; set; } = 300.0f;
    [Export] public int MaxHumanSlots { get; set; } = NetProtocol.MaxRoomSlots;
    [Export] public int EndlessPatrolBotCount { get; set; } = 4;
    [Export] public bool EnableDistantEntityThrottle { get; set; } = false;
    [Export] public float DistantEntityRangeMeters { get; set; } = 1400.0f;
    [Export] public float MetricsLogIntervalSeconds { get; set; } = 0.0f;

    private ENetConnection? _enet;
    private CombatSimulation? _combatSim;
    private DominationSimulation? _domSim;
    private bool IsOrbital => _domSim?.OrbitalBattlefield == true;
    private string ProtocolVersion => BattleMaps.Protocol(SessionMode, IsOrbital ? BattleMapId.Orbital : BattleMapId.Archipelago);
    private EndlessAirspaceSimulation? _endlessSim;
    private AzureServerOperations? _operations;
    private EliminationRoom? _elimination;
    private bool _titanclawEnabled;
    private RoomControl? _roomControl;
    private PosixSignalRegistration? _shutdownSignal;
    private volatile bool _shutdownRequested;

    private RoomSlot[] _slots = Array.Empty<RoomSlot>();
    private readonly Dictionary<ENetPacketPeer, int> _peerToSlot = new();
    private readonly Dictionary<ENetPacketPeer, ulong> _pendingHello = new();
    private readonly Dictionary<string, int> _tokenLastSlot = new();
    private readonly HashSet<int> _humanActorIds = new();
    private readonly List<BotAircraft> _activeBots = new(16);

    private uint _serverTick;
    private uint _snapshotSeq;
    private float _autoQuitTimer = -1.0f;
    private float? _customSupplyDuration;
    private float? _customSupplyCooldown;

    // Versioned Aircraft Stats & Match Economy Tracking
    private AircraftConfigSnapshot _lockedMatchConfig = AircraftCatalog.DefaultSnapshot;
    private string _currentMatchId = string.Empty;
    private string _currentMatchStartedUtc = string.Empty;
    private readonly Dictionary<string, MatchPlayerResultPayload> _matchParticipantSnapshots = new();
    private bool _duplicateResultTestFlag;
    public int LockedConfigVersion => _lockedMatchConfig.VersionNumber;

    // Live Performance & Bandwidth Telemetry
    private readonly List<double> _tickMsSamples = new(1024);
    private readonly List<double> _totalTickMsSamples = new(4096);
    private double _metricsWindowSeconds;
    private long _windowOutboundBytes;
    private long _windowSnapshotPackets;
    private long _windowPeerSecondsSamples;
    private double _totalActiveSeconds;
    private long _totalOutboundBytes;
    private long _totalSnapshotPackets;
    private long _totalPeerTicks;
    private int _peakHumans;
    private bool _finalMetricsPrinted;

    public override void _Ready()
    {
        _combatSim = GetNode<CombatSimulation>("../CombatSimulation");
        _domSim = GetNode<DominationSimulation>("../DominationSimulation");
        _endlessSim = GetNodeOrNull<EndlessAirspaceSimulation>("../EndlessAirspaceSimulation");
        if (_endlessSim == null)
        {
            _endlessSim = new EndlessAirspaceSimulation { Name = "EndlessAirspaceSimulation" };
            GetParent().AddChild(_endlessSim);
        }

        ParseCommandLineArgs();
        if (IsOrbital && SessionMode == ServerSessionMode.Domination)
            MaxHumanSlots = NetProtocol.MaxRoomSlots;
        if (SessionMode == ServerSessionMode.Elimination)
        {
            string controlDirectory = System.Environment.GetEnvironmentVariable("SKYBATTLE_ROOM_CONTROL_DIR") ?? (IsOrbital ? "/run/skybattle-elimination-orbital" : "/run/skybattle-elimination");
            if (!Directory.Exists(controlDirectory))
            {
                GD.PrintErr("[SERVER ERROR] Create the private room control directory and set SKYBATTLE_ROOM_CONTROL_DIR.");
                GetTree().Quit(2);
                return;
            }
            _elimination = new EliminationRoom();
            try { _roomControl = new RoomControl(controlDirectory, RunRoomCommand); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                GD.PrintErr($"[ROOM CONTROL] {error.Message}");
                GetTree().Quit(2);
                return;
            }
        }
        InitializeRoomSlots();

        _operations = AzureServerOperations.FromEnvironment(message => GD.Print(message), Time.GetTicksMsec());
        if ((_operations != null || _roomControl != null) && OperatingSystem.IsLinux())
        {
            _shutdownSignal = PosixSignalRegistration.Create(PosixSignal.SIGTERM, signal =>
            {
                signal.Cancel = true;
                _shutdownRequested = true;
            });
        }

        BindSimulationEvents();
        StartListening();

        if (SessionMode == ServerSessionMode.EndlessAirspace)
        {
            StartEndlessAuthoritativeSession();
        }
        else if ((SessionMode is ServerSessionMode.Domination or ServerSessionMode.CarrierBattle))
        {
            StartNewAuthoritativeMatch();
        }
    }

    public override void _ExitTree()
    {
        EmitMetricsSummary("FINAL");
        _shutdownSignal?.Dispose();
        _roomControl?.Dispose();
        _enet?.Destroy();
        _enet = null;
    }

    public override void _PhysicsProcess(double delta)
    {
        if (_shutdownRequested)
        {
            GetTree().Quit(0);
            return;
        }
        if (_enet == null || _combatSim == null || _domSim == null)
        {
            return;
        }

        long tickStartStamp = Stopwatch.GetTimestamp();

        float dt = (float)delta;
        _serverTick++;

        PollNetworkEvents();
        ulong now = Time.GetTicksMsec();
        List<ENetPacketPeer>? expiredPending = null;
        foreach (var pending in _pendingHello)
        {
            if (now >= pending.Value)
            {
                expiredPending ??= new List<ENetPacketPeer>();
                expiredPending.Add(pending.Key);
            }
        }
        if (expiredPending != null)
        {
            foreach (ENetPacketPeer p in expiredPending)
            {
                _pendingHello.Remove(p);
                p.PeerDisconnectNow(0);
            }
        }
        _operations?.Step(now, _peerToSlot.Count, _pendingHello.Count);
        if (_roomControl != null)
        {
            try { _roomControl.Poll(now); }
            catch (IOException error) { GD.PrintErr($"[ROOM CONTROL] {error.Message}"); }
            catch (UnauthorizedAccessException error) { GD.PrintErr($"[ROOM CONTROL] {error.Message}"); }
        }
        if (_elimination?.Step(dt) == true)
        {
            _combatSim.ClearProjectiles();
            BroadcastRoomState();
        }
        else if (_elimination != null && _serverTick % 60 == 0)
        {
            BroadcastRoomState();
        }

        bool weaponsAllowed = SessionMode switch
        {
            ServerSessionMode.EndlessAirspace => true,
            ServerSessionMode.Elimination => _elimination?.Phase == RoomPhase.Playing,
            _ => _domSim.IsMatchActive && _domSim.Outcome == MatchOutcome.InProgress
        };
        if (SessionMode == ServerSessionMode.CarrierBattle && _domSim.IsMatchActive)
        {
            bool blue = _slots[0].HumanAircraft?.CombatState.IsAlive == true;
            bool red = _slots[4].HumanAircraft?.CombatState.IsAlive == true;
            if (!blue || !red)
                _domSim.FinishCarrierBattle(blue == red ? MatchOutcome.Draw : blue ? MatchOutcome.BlueVictory : MatchOutcome.RedVictory);
            weaponsAllowed = _domSim.IsMatchActive;
        }
        _combatSim.WeaponsEnabled = weaponsAllowed;

        for (int i = 0; i < _slots.Length; i++)
        {
            if (SessionMode == ServerSessionMode.CarrierBattle && i % 4 == 0 && !_slots[i].HasHuman)
                _slots[i].HumanAircraft?.ResetInputSequence();
            if (_elimination == null || weaponsAllowed)
                _slots[i].HumanAircraft?.StepServerTick(dt, weaponsAllowed);
            else
                _slots[i].HumanAircraft?.ResetOnlineLaser();
        }

        // Broadcast authoritative world snapshots at 30 Hz (every 2 physics ticks at 60 Hz)
        if (_serverTick % 2 == 0 && _peerToSlot.Count > 0)
        {
            _snapshotSeq++;
            BroadcastWorldSnapshots();
        }

        // In Endless Airspace, broadcast lightweight zone & supply-drop state at 4 Hz (every 15 ticks)
        if (SessionMode == ServerSessionMode.EndlessAirspace && _serverTick % 15 == 0 && _peerToSlot.Count > 0 && _endlessSim != null)
        {
            byte[] endlessBytes = NetProtocol.WriteEndlessState(_endlessSim.BuildNetworkSnapshot(_peerToSlot.Count, _activeBots.Count));
            BroadcastUnreliable(endlessBytes);
        }

        double tickMs = (Stopwatch.GetTimestamp() - tickStartStamp) * 1000.0 / Stopwatch.Frequency;
        RecordTickMetrics(tickMs, dt);

        if (_autoQuitTimer > 0.0f)
        {
            _autoQuitTimer -= dt;
            if (_autoQuitTimer <= 0.0f)
            {
                GD.Print("[SERVER] Auto-quit timer elapsed. Shutting down cleanly.");
                EmitMetricsSummary("FINAL");
                GetTree().Quit(0);
            }
        }
    }

    private void InitializeRoomSlots()
    {
        if (SessionMode == ServerSessionMode.Elimination)
        {
            MaxHumanSlots = NetProtocol.MaxRoomSlots;
            _slots = Enumerable.Range(0, MaxHumanSlots)
                .Select(i => new RoomSlot { SlotIndex = i, TeamId = i + 1 }).ToArray();
            return;
        }
        if (SessionMode == ServerSessionMode.EndlessAirspace)
        {
            int bots = BotFillEnabled ? Mathf.Clamp(EndlessPatrolBotCount, 0, 16) : 0;
            int total = Mathf.Clamp(MaxHumanSlots, 2, 64) + bots;
            _slots = new RoomSlot[total];
            for (int i = 0; i < MaxHumanSlots; i++)
            {
                _slots[i] = new RoomSlot
                {
                    SlotIndex = i,
                    TeamId = (i % 2 == 0) ? DominationSimulation.TeamBlue : DominationSimulation.TeamRed,
                    IsDedicatedBotSlot = false
                };
            }
            for (int b = 0; b < bots; b++)
            {
                int slotIdx = MaxHumanSlots + b;
                _slots[slotIdx] = new RoomSlot
                {
                    SlotIndex = slotIdx,
                    TeamId = EndlessAirspaceSimulation.TeamRaiderBot,
                    IsDedicatedBotSlot = true
                };
            }
        }
        else
        {
            MaxHumanSlots = NetProtocol.MaxRoomSlots;
            _slots = new RoomSlot[NetProtocol.MaxRoomSlots];
            for (int i = 0; i < _slots.Length; i++)
            {
                _slots[i] = new RoomSlot
                {
                    SlotIndex = i,
                    TeamId = i < 4 ? DominationSimulation.TeamBlue : DominationSimulation.TeamRed,
                    IsDedicatedBotSlot = false
                };
            }
        }
    }

    private void ParseCommandLineArgs()
    {
        string[] args = OS.GetCmdlineUserArgs().Concat(OS.GetCmdlineArgs()).ToArray();
        bool portExplicitlySet = false;
        bool maxPlayersExplicitlySet = false;

        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--bind" && i + 1 < args.Length)
            {
                BindAddress = args[++i];
            }
            else if (args[i] == "--port" && i + 1 < args.Length && int.TryParse(args[i + 1], out int p))
            {
                Port = p;
                portExplicitlySet = true;
                i++;
            }
            else if (args[i] == "--enable-titanclaw")
            {
                _titanclawEnabled = true;
            }
            else if (args[i] == "--endless")
            {
                SessionMode = ServerSessionMode.EndlessAirspace;
            }
            else if (args[i] == "--mode" && i + 1 < args.Length)
            {
                string modeArg = args[++i].Trim().ToLowerInvariant();
                SessionMode = modeArg switch
                {
                    "carrier" => ServerSessionMode.CarrierBattle,
                    "endless" or "endless_airspace" => ServerSessionMode.EndlessAirspace,
                    "elimination" => ServerSessionMode.Elimination,
                    _ => ServerSessionMode.Domination
                };
            }
            else if (args[i] == "--max-players" && i + 1 < args.Length && int.TryParse(args[i + 1], out int mp))
            {
                MaxHumanSlots = Mathf.Clamp(mp, 2, 64);
                maxPlayersExplicitlySet = true;
                i++;
            }
            else if (args[i] == "--endless-bots" && i + 1 < args.Length && int.TryParse(args[i + 1], out int eb))
            {
                EndlessPatrolBotCount = Mathf.Clamp(eb, 0, 16);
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
                EnableDistantEntityThrottle = true;
            }
            else if (args[i] == "--no-distant-throttle")
            {
                EnableDistantEntityThrottle = false;
            }
            else if (args[i] == "--distant-range" && i + 1 < args.Length &&
                     float.TryParse(args[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out float dr))
            {
                DistantEntityRangeMeters = Mathf.Clamp(dr, 300.0f, 5000.0f);
                i++;
            }
            else if (args[i] == "--metrics-interval" && i + 1 < args.Length &&
                     float.TryParse(args[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out float mi))
            {
                MetricsLogIntervalSeconds = Mathf.Max(0.0f, mi);
                i++;
            }
            else if (args[i] == "--match-duration" && i + 1 < args.Length &&
                     float.TryParse(args[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out float dur))
            {
                CustomMatchDurationSeconds = dur;
                i++;
            }
            else if (args[i] == "--no-bots")
            {
                BotFillEnabled = false;
            }
            else if (args[i] == "--bot-fill")
            {
                BotFillEnabled = true;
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

        if (SessionMode == ServerSessionMode.EndlessAirspace)
        {
            if (!portExplicitlySet) Port = NetProtocol.DefaultEndlessPort;
            if (!maxPlayersExplicitlySet) MaxHumanSlots = NetProtocol.DefaultEndlessMaxPlayers;
        }
        else if (SessionMode == ServerSessionMode.CarrierBattle && !portExplicitlySet) Port = NetProtocol.CarrierPort;
        else if (SessionMode == ServerSessionMode.Elimination && !portExplicitlySet)
        {
            Port = NetProtocol.DefaultEliminationPort;
        }
        if (IsOrbital && !portExplicitlySet) Port = BattleMaps.Port(SessionMode, BattleMapId.Orbital);
    }

    private void StartListening()
    {
        _enet = new ENetConnection();
        int maxPeers = Mathf.Max(32, MaxHumanSlots + 8);
        Error err = _enet.CreateHostBound(BindAddress, Port, maxPeers: maxPeers, maxChannels: 2);
        if (err != Error.Ok)
        {
            GD.PrintErr($"[SERVER ERROR] Failed to bind ENet UDP socket on {BindAddress}:{Port} (err={err})");
            GetTree().Quit(2);
            return;
        }

        if (SessionMode == ServerSessionMode.EndlessAirspace)
        {
            GD.Print(
                $"[SERVER READY] Mode=EndlessAirspace | UDP {BindAddress}:{Port} | protocol={NetProtocol.CurrentVersion} | " +
                $"maxPlayers={MaxHumanSlots} | patrolBots={(BotFillEnabled ? EndlessPatrolBotCount : 0)} | " +
                $"distantThrottle={EnableDistantEntityThrottle} ({DistantEntityRangeMeters:F0}m)");
        }
        else if (SessionMode == ServerSessionMode.Elimination)
        {
            GD.Print($"[SERVER READY] Mode=Elimination | UDP {BindAddress}:{Port} | Awaiting room creation");
        }
        else
        {
            GD.Print($"[SERVER READY] Mode={SessionMode} | Map={BattleMaps.Code(IsOrbital ? BattleMapId.Orbital : BattleMapId.Archipelago)} | Listening on UDP {BindAddress}:{Port} | protocol={ProtocolVersion} | botFill={BotFillEnabled} | duration={CustomMatchDurationSeconds:F0}s");
        }
    }

    private void BindSimulationEvents()
    {
        if (_combatSim != null)
        {
            _combatSim.GunShotFired += (shooterId, pos, vel) =>
                BroadcastReliable(NetProtocol.WriteGunShotEvent(shooterId, pos, vel));

            _combatSim.DamageApplied += ev =>
            {
                if (ev.Weapon != WeaponKind.Laser || ev.ShieldJustBroke || ev.VictimDestroyed || _serverTick % 6u == 0u)
                    BroadcastReliable(NetProtocol.WriteDamageEvent(ev));
                if (ev.VictimDestroyed) RecordRoomElimination(ev.VictimId, ev.AttackerId, "do va chạm");
            };

            _combatSim.ActorExploded += (actorId, pos) =>
                BroadcastReliable(NetProtocol.WriteExplosionEvent(actorId, pos));

            _combatSim.MissileLaunched += (ownerId, position) =>
                BroadcastReliable(NetProtocol.WriteMissileLaunchedEvent(ownerId, position));

            _combatSim.MissileDetonated += (pos, hitActor) =>
                BroadcastReliable(NetProtocol.WriteMissileDetonatedEvent(pos, hitActor));
        }

        if (_domSim != null)
        {
            _domSim.MatchEnded += outcome =>
            {
                if ((SessionMode is not (ServerSessionMode.Domination or ServerSessionMode.CarrierBattle))) return;
                GD.Print($"[SERVER MATCH ENDED] matchId={_currentMatchId} config=v{_lockedMatchConfig.VersionNumber} outcome={outcome} | Blue={_domSim.BlueScore} | Red={_domSim.RedScore}");
                BroadcastReliable(NetProtocol.WriteMatchEndedEvent(outcome, _domSim.BlueScore, _domSim.RedScore));
                CaptureConnectedMatchParticipants();
                if (_matchParticipantSnapshots.Count > 0 && !string.IsNullOrEmpty(_currentMatchId))
                {
                    var participants = _matchParticipantSnapshots.Values.ToArray();
                    string matchId = _currentMatchId;
                    int ver = _lockedMatchConfig.VersionNumber;
                    string outStr = outcome.ToString();
                    int blue = _domSim.BlueScore;
                    int red = _domSim.RedScore;
                    int durSec = Mathf.RoundToInt(CustomMatchDurationSeconds - _domSim.RemainingSeconds);
                    string startUtc = _currentMatchStartedUtc;
                    string endUtc = DateTime.UtcNow.ToString("O");
                    bool dupTest = _duplicateResultTestFlag;
                    _ = System.Threading.Tasks.Task.Run(async () =>
                    {
                        await BackendEconomyClient.SubmitDominationMatchResultAsync(
                            matchId, ver, outStr, blue, red, durSec, startUtc, endUtc, participants);
                        if (dupTest)
                        {
                            // Deliberate duplicate submission check to verify backend idempotency in E2E tests
                            await BackendEconomyClient.SubmitDominationMatchResultAsync(
                                matchId, ver, outStr, blue, red, durSec, startUtc, endUtc, participants);
                        }
                    });
                }
            };
        }

        if (_endlessSim != null)
        {
            _endlessSim.SupplyDropSpawned += drop =>
            {
                GD.Print($"[ENDLESS SUPPLY] Spawned Crate #{drop.EventId} at {drop.Position} (duration={drop.RemainingSeconds:F0}s)");
                BroadcastReliable(NetProtocol.WriteEndlessEvent(EndlessNetEventKind.SupplySpawned, drop.EventId, -1, string.Empty, drop.Position));
                BroadcastReliable(NetProtocol.WriteEndlessState(_endlessSim.BuildNetworkSnapshot(_peerToSlot.Count, _activeBots.Count)));
            };

            _endlessSim.SupplyDropClaimed += (drop, winner) =>
            {
                GD.Print($"[ENDLESS SUPPLY] Crate #{drop.EventId} CLAIMED by '{winner.DisplayName}' (ActorId={winner.ActorId})! TotalClaims={drop.TotalClaims}");
                BroadcastReliable(NetProtocol.WriteEndlessEvent(EndlessNetEventKind.SupplyClaimed, drop.EventId, winner.ActorId, winner.DisplayName, drop.Position));
                BroadcastReliable(NetProtocol.WriteEndlessState(_endlessSim.BuildNetworkSnapshot(_peerToSlot.Count, _activeBots.Count)));
            };

            _endlessSim.SupplyDropExpired += drop =>
            {
                GD.Print($"[ENDLESS SUPPLY] Crate #{drop.EventId} expired without claim. Next drop in {drop.RemainingSeconds:F0}s.");
                BroadcastReliable(NetProtocol.WriteEndlessEvent(EndlessNetEventKind.SupplyExpired, drop.EventId, -1, string.Empty, drop.Position));
                BroadcastReliable(NetProtocol.WriteEndlessState(_endlessSim.BuildNetworkSnapshot(_peerToSlot.Count, _activeBots.Count)));
            };
        }
    }

    private void RefreshLockedMatchConfig()
    {
        _rocketCatalogVersion = SkyBattle3D.Rockets.RocketSources.FetchCatalogAsync(null).GetAwaiter().GetResult()?.Version ?? _rocketCatalogVersion;
        AircraftConfigSnapshot? fetched = BackendEconomyClient.FetchPublishedConfigSync(1200);
        if (fetched != null)
        {
            _lockedMatchConfig = fetched;
        }
        GD.Print($"[SERVER CONFIG LOCKED] mode={SessionMode} configVersion=v{_lockedMatchConfig.VersionNumber}");
    }

    private void CaptureSlotMatchParticipant(RoomSlot slot)
    {
        if (slot.HumanAircraft == null) return;
        string key = !string.IsNullOrWhiteSpace(slot.VerifiedPlayerId)
            ? slot.VerifiedPlayerId!
            : slot.PlayerAccountToken;
        if (string.IsNullOrWhiteSpace(key)) return;

        string acCode = _lockedMatchConfig.Get(slot.ApprovedClass).CodeId;
        _matchParticipantSnapshots[key] = new MatchPlayerResultPayload(
            string.IsNullOrWhiteSpace(slot.PlayerAccountToken) ? null : slot.PlayerAccountToken,
            slot.VerifiedPlayerId,
            slot.Callsign,
            slot.TeamId,
            acCode,
            slot.HumanAircraft.CombatState.Kills,
            slot.HumanAircraft.CombatState.Deaths);
    }

    private void CaptureConnectedMatchParticipants()
    {
        for (int i = 0; i < _slots.Length; i++)
        {
            if (_slots[i].HasHuman)
            {
                CaptureSlotMatchParticipant(_slots[i]);
            }
        }
    }

    private (byte SlotIndex, byte ClassId)[] BuildSlotClassPairs()
    {
        List<(byte, byte)> list = new(_peerToSlot.Count);
        for (int i = 0; i < _slots.Length; i++)
        {
            if (_slots[i].HumanAircraft != null)
            {
                list.Add(((byte)_slots[i].SlotIndex, (byte)_slots[i].ApprovedClass));
            }
        }
        return list.ToArray();
    }

    private void StartEndlessAuthoritativeSession()
    {
        if (_combatSim == null || _domSim == null || _endlessSim == null)
        {
            return;
        }

        RefreshLockedMatchConfig();
        _domSim.StopMatch();
        _combatSim.ResetArena(clearActorStats: true);
        _combatSim.WeaponsEnabled = true;

        _endlessSim.StartAuthoritativeSession(
            _combatSim,
            isEligibleHumanClaimer: actorId => _humanActorIds.Contains(actorId),
            onGrantSupplyReward: winner =>
            {
                if (winner is ServerPlayerAircraft playerPlane)
                {
                    playerPlane.ApplySupplyDropReward();
                }
            },
            activeDurationOverride: _customSupplyDuration,
            cooldownOverride: _customSupplyCooldown);

        // Spawn persistent patrol bots in dedicated bot slots
        int botIdx = 0;
        for (int i = 0; i < _slots.Length; i++)
        {
            if (_slots[i].IsDedicatedBotSlot && !_slots[i].HasBot)
            {
                SpawnEndlessPatrolBot(_slots[i], botIdx++);
            }
        }

        GD.Print($"[SERVER ENDLESS] Persistent session active (humanSlots={MaxHumanSlots}, patrolBots={_activeBots.Count}, supplyCrate=#{_endlessSim.SupplyDrop.EventId}).");
    }

    private void StartNewAuthoritativeMatch()
    {
        if (_combatSim == null || _domSim == null)
        {
            return;
        }

        RefreshLockedMatchConfig();
        _currentMatchId = $"dom_{DateTime.UtcNow:yyyyMMddHHmmss}_{Guid.NewGuid().ToString("N")[..8]}";
        _currentMatchStartedUtc = DateTime.UtcNow.ToString("O");
        _matchParticipantSnapshots.Clear();

        _endlessSim?.StopSession();
        _combatSim.ResetArena(clearActorStats: true);
        _combatSim.WeaponsEnabled = true;
        _domSim.StartNewMatch(CustomMatchDurationSeconds);
        _domSim.CarrierBattleEnabled = SessionMode == ServerSessionMode.CarrierBattle;
        if (_domSim.CarrierBattleEnabled) ResetCarriers();

        for (int i = 0; i < _slots.Length; i++)
        {
            RoomSlot slot = _slots[i];
            if (slot.HasHuman && slot.HumanAircraft != null)
            {
                slot.HumanAircraft.ApplyAircraftSpec(_lockedMatchConfig.Get(slot.ApprovedClass));
                slot.HumanAircraft.CombatState.ResetFull(_combatSim.Config, clearStats: true);
                slot.HumanAircraft.ResetToTeamSpawn();
                if (SessionMode == ServerSessionMode.CarrierBattle) BoardCarrierPilot(slot.HumanAircraft);
                else if (!IsOrbital) slot.HumanAircraft.BeginRunwayDeparture(LaunchAirfields.ForTeam(slot.TeamId, slot.SlotIndex % 4));
            }
        }

        if (SessionMode != ServerSessionMode.CarrierBattle) RefreshBotFill();
        if (!IsOrbital)
        {
            foreach (RoomSlot slot in _slots)
                slot.BotAircraft?.BeginRunwayDeparture(LaunchAirfields.ForTeam(slot.TeamId, slot.SlotIndex % 4));
        }
        BroadcastReliable(NetProtocol.WriteMatchResetEvent(_serverTick));
        BroadcastRoster();
        GD.Print($"[SERVER] Match started matchId={_currentMatchId} config=v{_lockedMatchConfig.VersionNumber} (duration={CustomMatchDurationSeconds:F0}s, humans={_peerToSlot.Count}, bots={_activeBots.Count}).");
    }

    private void RefreshBotFill()
    {
        if ((SessionMode is not (ServerSessionMode.Domination or ServerSessionMode.CarrierBattle)) || _combatSim == null || _domSim == null)
        {
            return;
        }

        for (int i = 0; i < _slots.Length; i++)
        {
            RoomSlot slot = _slots[i];
            if (SessionMode == ServerSessionMode.CarrierBattle && i % 4 == 0) continue;
            if (slot.HasHuman)
            {
                RemoveBotFromSlot(slot);
            }
            else if (BotFillEnabled && !slot.HasBot)
            {
                SpawnServerBotInSlot(slot);
            }
            else if (!BotFillEnabled && slot.HasBot)
            {
                RemoveBotFromSlot(slot);
            }
        }
    }

    private void SpawnEndlessPatrolBot(RoomSlot slot, int botIndex)
    {
        if (_combatSim == null) return;

        string callsign = $"Raider-{botIndex + 1:00}";
        BotAircraft bot = CreateLightweightServerBot(callsign, collisionLayer: 4u, throttleCap: 0.56f);
        bot.CustomRespawnLocator = _ => EndlessAirspaceSimulation.GetBotPatrolSpawnTransform(botIndex, _endlessSim!.Map);
        AddChild(bot);

        Transform3D spawnXf = EndlessAirspaceSimulation.GetBotPatrolSpawnTransform(botIndex, _endlessSim!.Map);
        Vector3 patrolHub = botIndex % 2 == 0
            ? _endlessSim!.Zones[1].WorldCenter + new Vector3(0, IsOrbital ? 0 : 175, 0)
            : IsOrbital ? new Vector3((botIndex % 4 - 1.5f) * 180, 500, 700)
                : new Vector3((botIndex % 4 - 1.5f) * 180.0f, 185.0f, -1720.0f);

        bot.Initialize(
            _combatSim,
            fixedPrimaryEnemy: null,
            actorId: slot.ActorId,
            callsign: callsign,
            spawnTransform: spawnXf,
            patrolAnchor: patrolHub,
            allowAttack: true,
            teamId: EndlessAirspaceSimulation.TeamRaiderBot,
            slotIndex: botIndex,
            domSim: null,
            teamBotsRef: _activeBots);

        slot.BotAircraft = bot;
        slot.Callsign = callsign;
        _activeBots.Add(bot);
    }

    private void SpawnServerBotInSlot(RoomSlot slot)
    {
        if (_combatSim == null || _domSim == null) return;

        string prefix = slot.TeamId == DominationSimulation.TeamBlue ? "Bot-Azure" : "Bot-Crimson";
        string callsign = $"{prefix}-{(slot.SlotIndex % 4) + 1}";

        BotAircraft bot = CreateLightweightServerBot(
            callsign,
            collisionLayer: slot.TeamId == DominationSimulation.TeamBlue ? 2u : 4u,
            throttleCap: 0.58f);
        AddChild(bot);

        Transform3D spawnXf = _domSim.GetBattlefieldSpawn(slot.TeamId, slot.SlotIndex % 4);
        bot.Initialize(
            _combatSim,
            fixedPrimaryEnemy: null,
            actorId: slot.ActorId,
            callsign: callsign,
            spawnTransform: spawnXf,
            patrolAnchor: IsOrbital ? _domSim.Zones[(slot.SlotIndex % 4) % 3].WorldPosition
                : DominationSimulation.ZoneACenter + new Vector3(0, 155, 0),
            allowAttack: true,
            teamId: slot.TeamId,
            slotIndex: slot.SlotIndex % 4,
            domSim: _domSim,
            teamBotsRef: _activeBots);

        slot.BotAircraft = bot;
        slot.Callsign = callsign;
        _activeBots.Add(bot);
    }

    private static BotAircraft CreateLightweightServerBot(string callsign, uint collisionLayer, float throttleCap)
    {
        BotAircraft bot = new()
        {
            Name = $"Server_{callsign}",
            CollisionLayer = collisionLayer,
            CollisionMask = CombatSimulation.FlightCollisionMask,
            MotionMode = CharacterBody3D.MotionModeEnum.Floating,
            CruiseThrottleCap = throttleCap
        };
        bot.AddChild(new CollisionShape3D
        {
            Name = "FuselageCollision",
            Position = new Vector3(0, 0.28f, -0.35f),
            Shape = new BoxShape3D { Size = new Vector3(2.1f, 1.55f, 7.6f) }
        });
        bot.AddChild(new CollisionShape3D
        {
            Name = "WingsCollision",
            Position = new Vector3(0, 0.06f, 0.25f),
            Shape = new BoxShape3D { Size = new Vector3(7.8f, 0.55f, 2.9f) }
        });
        return bot;
    }

    private void RemoveBotFromSlot(RoomSlot slot)
    {
        if (slot.BotAircraft == null) return;

        _combatSim?.UnregisterActor(slot.ActorId);
        _activeBots.Remove(slot.BotAircraft);
        if (IsInstanceValid(slot.BotAircraft))
        {
            slot.BotAircraft.CollisionLayer = 0;
            slot.BotAircraft.SetPhysicsProcess(false);
            slot.BotAircraft.QueueFree();
        }
        slot.BotAircraft = null;
        if (!slot.HasHuman)
        {
            slot.Callsign = string.Empty;
        }
    }

    private void PollNetworkEvents()
    {
        if (_enet == null) return;

        while (true)
        {
            Godot.Collections.Array ev = _enet.Service(0);
            if (ev.Count == 0) break;

            ENetConnection.EventType evType = (ENetConnection.EventType)(int)ev[0];
            if (evType == ENetConnection.EventType.None) break;

            ENetPacketPeer? peer = ev[1].Obj as ENetPacketPeer;
            if (peer == null) continue;

            switch (evType)
            {
                case ENetConnection.EventType.Connect:
                    if (_operations != null || _elimination != null)
                    {
                        ulong now = Time.GetTicksMsec();
                        _pendingHello[peer] = now + 10_000;
                        _operations?.NoteConnection(now);
                    }
                    peer.SetTimeout(16, 4000, 10000);
                    peer.PingInterval(500);
                    break;

                case ENetConnection.EventType.Disconnect:
                    HandlePeerDisconnected(peer, "peer disconnected");
                    break;

                case ENetConnection.EventType.Receive:
                    while (peer.GetAvailablePacketCount() > 0)
                    {
                        byte[] raw = peer.GetPacket();
                        if (raw.Length > 0)
                        {
                            HandlePacketFromPeer(peer, raw);
                        }
                    }
                    break;
            }
        }
    }

    private void HandlePacketFromPeer(ENetPacketPeer peer, byte[] raw)
    {
        try
        {
            using MemoryStream ms = new(raw);
            using BinaryReader br = new(ms);
            NetMsgType msgType = (NetMsgType)br.ReadByte();

            switch (msgType)
            {
                case NetMsgType.C2S_Hello:
                    HandleClientHello(peer, br);
                    break;

                case NetMsgType.C2S_RequestCarrierControl:
                    if (SessionMode == ServerSessionMode.CarrierBattle) TryTransferCarrierControl(peer);
                    break;
                case NetMsgType.C2S_Input:
                    if ((_elimination == null || _elimination.Phase == RoomPhase.Playing) &&
                        _peerToSlot.TryGetValue(peer, out int slotIdx))
                    {
                        ClientInputPacket input = NetProtocol.ReadInput(br);
                        _slots[slotIdx].HumanAircraft?.AcceptClientInput(input);
                    }
                    break;

                case NetMsgType.C2S_AircraftAppearance when SessionMode != ServerSessionMode.CarrierBattle:
                    _ = br.ReadInt32(); // The authenticated peer determines its own slot.
                    bool apex = br.ReadBoolean();
                    if (_peerToSlot.TryGetValue(peer, out int appearanceSlot) &&
                        string.IsNullOrEmpty(_slots[appearanceSlot].PlayerAccountToken) &&
                        _slots[appearanceSlot].HumanAircraft?.CombatState.Titanclaw == null &&
                        (_slots[appearanceSlot].UsesApexAppearance != apex || _slots[appearanceSlot].UsesKittyAppearance))
                    {
                        _slots[appearanceSlot].UsesApexAppearance = apex;
                        _slots[appearanceSlot].UsesKittyAppearance = false;
                        _slots[appearanceSlot].ApprovedClass = apex ? AircraftClassId.VelyxApex : AircraftClassId.FalconX;
                        BroadcastReliable(NetProtocol.WriteAircraftAppearance(false, appearanceSlot, apex));
                    }
                    break;

                case NetMsgType.C2S_ExclusiveAppearance when SessionMode != ServerSessionMode.CarrierBattle:
                    _ = br.ReadInt32();
                    byte exclusive = br.ReadByte();
                    if (exclusive == (byte)AircraftClassId.KittyNeon &&
                        _peerToSlot.TryGetValue(peer, out int exclusiveSlot) &&
                        string.IsNullOrEmpty(_slots[exclusiveSlot].PlayerAccountToken) &&
                        _slots[exclusiveSlot].HumanAircraft?.CombatState.Titanclaw == null && !_slots[exclusiveSlot].UsesKittyAppearance)
                    {
                        _slots[exclusiveSlot].UsesKittyAppearance = true;
                        _slots[exclusiveSlot].UsesApexAppearance = false;
                        _slots[exclusiveSlot].ApprovedClass = AircraftClassId.KittyNeon;
                        BroadcastReliable(NetProtocol.WriteExclusiveAppearance(false, exclusiveSlot, exclusive));
                    }
                    break;

                case NetMsgType.C2S_RequestReplay:
                    if ((SessionMode is ServerSessionMode.Domination or ServerSessionMode.CarrierBattle) &&
                        _peerToSlot.ContainsKey(peer) && _domSim != null && !_domSim.IsMatchActive)
                    {
                        GD.Print("[SERVER] Replay requested by authenticated client. Restarting match!");
                        StartNewAuthoritativeMatch();
                    }
                    break;

                case NetMsgType.C2S_LeaveRoom:
                    HandlePeerDisconnected(peer, "graceful C2S_LeaveRoom");
                    peer.PeerDisconnectLater(0);
                    break;
            }
        }
        catch (Exception ex)
        {
            GD.PrintErr($"[SERVER] Malformed packet from {peer.GetRemoteAddress()}: {ex.Message}");
        }
    }

    private void HandleClientHello(ENetPacketPeer peer, BinaryReader br)
    {
        (string version, string sessionToken, string rawCallsign) = NetProtocol.ReadHello(br);
        _pendingHello.Remove(peer);

        if (_operations?.ShuttingDown == true)
        {
            peer.Send(0, NetProtocol.WriteJoinRejected("Máy chủ đang tắt vì phòng trống. Hãy nhờ quản trị viên bật lại."), (int)ENetPacketPeer.FlagReliable);
            _enet?.Flush();
            peer.PeerDisconnectLater(3);
            return;
        }

        string expectedVersion = ProtocolVersion;
        if (version != expectedVersion)
        {
            GD.Print("[SERVER] Rejected incompatible client version.");
            peer.Send(0, NetProtocol.WriteJoinRejected($"Phiên bản client không tương thích (yêu cầu {expectedVersion})"), (int)ENetPacketPeer.FlagReliable);
            _enet?.Flush();
            peer.PeerDisconnectLater(1);
            return;
        }

        if (_elimination != null)
        {
            string code = br.ReadString();
            if (_elimination.Phase == RoomPhase.Closed || code != _elimination.Code || sessionToken.Length is < 12 or > 64)
            {
                peer.Send(0, NetProtocol.WriteJoinRejected("Mã phòng không hợp lệ hoặc phòng đã đóng."), (int)ENetPacketPeer.FlagReliable);
                _enet?.Flush();
                peer.PeerDisconnectLater(2);
                return;
            }
            if (_elimination.IsLocked && !_peerToSlot.ContainsKey(peer))
            {
                peer.Send(0, NetProtocol.WriteJoinRejected("Phòng riêng đang khóa. Hãy nhờ admin mở cửa vào phòng."),
                    (int)ENetPacketPeer.FlagReliable);
                _enet?.Flush();
                peer.PeerDisconnectLater(2);
                return;
            }
        }

        (string playerAccountToken, string requestedAircraftCode) = NetProtocol.ReadHelloTrailingM11(br);
        bool hasFlagshipExtension = br.BaseStream.Position < br.BaseStream.Length && br.ReadBoolean();
        bool hasLaserExtension = br.BaseStream.Position < br.BaseStream.Length && br.ReadBoolean();
        BattleMapId requestedMap = br.BaseStream.Position < br.BaseStream.Length ? (BattleMapId)br.ReadByte()
            : version == NetProtocol.OrbitalVersion ? BattleMapId.Orbital : BattleMapId.Archipelago;
        BattleMapId serverMap = IsOrbital ? BattleMapId.Orbital : BattleMapId.Archipelago;
        if (requestedMap != serverMap)
        {
            peer.Send(0, NetProtocol.WriteJoinRejected($"Máy chủ đang dùng {BattleMaps.Name(serverMap)}. Hãy chọn đúng bản đồ trong sảnh."),
                (int)ENetPacketPeer.FlagReliable);
            _enet?.Flush();
            peer.PeerDisconnectLater(1);
            return;
        }
        bool flagshipRoom = _titanclawEnabled;
        bool wantsFlagship = requestedAircraftCode == TitanclawDefinition.CodeId;
        if ((flagshipRoom && !hasFlagshipExtension) || (wantsFlagship && !flagshipRoom))
        {
            string reason = flagshipRoom ? "Hãy cập nhật game để vào phiên hỗ trợ TITANCLAW-X."
                : "Phòng này chưa hỗ trợ TITANCLAW-X. Hãy chọn máy bay khác.";
            peer.Send(0, NetProtocol.WriteJoinRejected(reason), (int)ENetPacketPeer.FlagReliable);
            _enet?.Flush();
            peer.PeerDisconnectLater(1);
            return;
        }


        if (_peerToSlot.TryGetValue(peer, out int existingSlotIdx))
        {
            SendWelcomeToSlot(peer, _slots[existingSlotIdx]);
            return;
        }

        string safeCallsign = string.IsNullOrWhiteSpace(rawCallsign) ? "FalconPilot" : rawCallsign.Trim();
        if (_elimination != null && safeCallsign.Any(char.IsControl)) safeCallsign = "FalconPilot";
        if (safeCallsign.Length > 18) safeCallsign = safeCallsign[..18];

        bool allowGuest = BackendEconomyClient.IsBackendDisabledByCli();
        ServerJoinVerification verified = allowGuest && SessionMode == ServerSessionMode.EndlessAirspace &&
            flagshipRoom && wantsFlagship && string.IsNullOrEmpty(playerAccountToken)
            ? new ServerJoinVerification(null, AircraftClassId.Titanclaw, TitanclawDefinition.CodeId, false,
                "Operator-enabled Endless flagship trial", _lockedMatchConfig.VersionNumber)
            : BackendEconomyClient.VerifyServerJoinSync(playerAccountToken, safeCallsign, requestedAircraftCode);
        if (!verified.JoinAllowed || (!allowGuest && string.IsNullOrEmpty(verified.PlayerId)))
        {
            string reason = verified.JoinAllowed
                ? "Hãy đăng nhập Google trước khi vào trận."
                : verified.Reason;
            peer.Send(0, NetProtocol.WriteJoinRejected(reason), (int)ENetPacketPeer.FlagReliable);
            _enet?.Flush();
            peer.PeerDisconnectLater(1);
            return;
        }

        if (!string.IsNullOrWhiteSpace(verified.VerifiedCallsign)) safeCallsign = verified.VerifiedCallsign;
        if (!flagshipRoom && verified.ApprovedClassId == AircraftClassId.Titanclaw)
            verified = verified with { ApprovedClassId = AircraftClassId.FalconX, ApprovedAircraftCode = "falcon_x", FallbackApplied = true };

        if (SessionMode != ServerSessionMode.CarrierBattle && verified.ApprovedClassId == AircraftClassId.Colossus)
        {
            peer.Send(0, NetProtocol.WriteJoinRejected("Colossus dùng trong chế độ Chiến hạm 4v4."), (int)ENetPacketPeer.FlagReliable);
            peer.PeerDisconnectLater(1);
            return;
        }

        if (SessionMode == ServerSessionMode.CarrierBattle && !string.IsNullOrEmpty(verified.PlayerId) &&
            _slots.Any(slot => slot.HasHuman && slot.VerifiedPlayerId == verified.PlayerId && slot.SessionToken != sessionToken))
        {
            peer.Send(0, NetProtocol.WriteJoinRejected("Tài khoản này đã có người chơi trong trận."), (int)ENetPacketPeer.FlagReliable);
            peer.PeerDisconnectLater(1);
            return;
        }

        // Clean up any zombie connection sharing the same SessionToken before reclaiming slot
        if (!string.IsNullOrWhiteSpace(sessionToken))
        {
            for (int i = 0; i < MaxHumanSlots; i++)
            {
                if (_slots[i].HasHuman && _slots[i].SessionToken == sessionToken && _slots[i].Peer != null)
                {
                    if (_elimination != null || _slots[i].VerifiedPlayerId != verified.PlayerId)
                    {
                        peer.Send(0, NetProtocol.WriteJoinRejected("Phi công này đang kết nối. Hãy thử lại khi phiên cũ đã ngắt."), (int)ENetPacketPeer.FlagReliable);
                        _enet?.Flush();
                        peer.PeerDisconnectLater(2);
                        return;
                    }
                    ENetPacketPeer oldPeer = _slots[i].Peer!;
                    HandlePeerDisconnected(oldPeer, "superseded by rejoin SessionToken");
                    oldPeer.PeerDisconnectNow(0);
                    break;
                }
            }
        }

        int chosenSlot = SessionMode == ServerSessionMode.CarrierBattle
            ? ChooseCarrierSlot(verified.ApprovedClassId == AircraftClassId.Colossus) : ChooseSlotForJoin(sessionToken);
        if (chosenSlot < 0)
        {
            int capacity = _elimination?.Capacity ?? MaxHumanSlots;
            peer.Send(0, NetProtocol.WriteJoinRejected($"Phòng đã đầy ({capacity} chỗ)."), (int)ENetPacketPeer.FlagReliable);
            _enet?.Flush();
            peer.PeerDisconnectLater(2);
            return;
        }

        RoomSlot slot = _slots[chosenSlot];
        RemoveBotFromSlot(slot);
        if (SessionMode == ServerSessionMode.CarrierBattle && chosenSlot % 4 == 0 && slot.HumanAircraft != null)
        {
            AttachCarrierCaptain(slot, peer, safeCallsign, sessionToken, playerAccountToken, verified);
            return;
        }

        ServerPlayerAircraft playerBody = new()
        {
            Name = $"ServerPlayer_Slot{chosenSlot}",
            SupportsOnlineLaser = hasLaserExtension
        };
        playerBody.PlayerAccountToken = playerAccountToken;
        playerBody.VerifiedPlayerId = verified.PlayerId;
        if (_elimination != null)
        {
            playerBody.CustomSpawnLocator = GetEliminationSpawn;
            playerBody.AllowManualReset = false;
        }
        else if (SessionMode == ServerSessionMode.EndlessAirspace)
        {
            playerBody.CustomSpawnLocator = p =>
            {
                Transform3D spawn = EndlessAirspaceSimulation.GetLaunchSpawnTransform(p.SlotIndex, _endlessSim!.Map);
                if (p.CombatState.AircraftClass == AircraftClassId.Titanclaw)
                    spawn.Origin += Vector3.Up * 135f;
                return spawn;
            };
            playerBody.IsPositionWeaponsSuppressed = _endlessSim!.IsInSafeZone;
        }
        else if (IsOrbital) playerBody.CustomSpawnLocator = p => _domSim!.GetBattlefieldSpawn(p.TeamId, p.SlotIndex % 4);
        if (SessionMode == ServerSessionMode.CarrierBattle) ConfigureCarrierPilot(playerBody);
        AddChild(playerBody);
        playerBody.Initialize(_combatSim!, chosenSlot, slot.ActorId, slot.TeamId, safeCallsign, sessionToken, verified.ApprovedClassId);
        AircraftClassSpec joinSpec = _lockedMatchConfig.Get(verified.ApprovedClassId);
        playerBody.ApplyAircraftSpec(joinSpec);
        playerBody.ResetToTeamSpawn();
        if (_elimination != null)
        {
            playerBody.SetEliminationAircraftActive(false);
        }
        else if (SessionMode == ServerSessionMode.EndlessAirspace && !IsOrbital)
        {
            playerBody.BeginRunwayDeparture(LaunchAirfields.ForPlayer(chosenSlot));
        }
        else if (SessionMode == ServerSessionMode.CarrierBattle)
        {
            BoardCarrierPilot(playerBody);
        }
        else if (!IsOrbital && _domSim?.IsMatchActive == true)
        {
            playerBody.BeginRunwayDeparture(LaunchAirfields.ForTeam(slot.TeamId, chosenSlot % 4));
        }

        slot.Peer = peer;
        slot.HumanAircraft = playerBody;
        slot.Callsign = safeCallsign;
        slot.SessionToken = sessionToken;
        slot.PlayerAccountToken = playerAccountToken;
        slot.VerifiedPlayerId = verified.PlayerId;
        slot.ApprovedClass = verified.ApprovedClassId;
        slot.UsesApexAppearance = verified.ApprovedClassId == AircraftClassId.VelyxApex;
        slot.UsesKittyAppearance = verified.ApprovedClassId == AircraftClassId.KittyNeon;

        _peerToSlot[peer] = chosenSlot;
        _humanActorIds.Add(slot.ActorId);
        if (_peerToSlot.Count > _peakHumans) _peakHumans = _peerToSlot.Count;
        if (!string.IsNullOrWhiteSpace(sessionToken))
        {
            _tokenLastSlot[sessionToken] = chosenSlot;
        }

        GD.Print($"[SERVER JOIN] mode={SessionMode} '{safeCallsign}' -> Slot {chosenSlot} (Team={slot.TeamId}, ActorId={slot.ActorId}, Aircraft={verified.ApprovedAircraftCode}, Config=v{_lockedMatchConfig.VersionNumber}, Fallback={verified.FallbackApplied}) | Humans={_peerToSlot.Count}/{MaxHumanSlots}, Bots={_activeBots.Count}");

        SendWelcomeToSlot(peer, slot);
        BroadcastRoster();
        BroadcastRoomState();
        if (SessionMode == ServerSessionMode.EndlessAirspace && _endlessSim != null)
        {
            BroadcastReliable(NetProtocol.WriteEndlessState(_endlessSim.BuildNetworkSnapshot(_peerToSlot.Count, _activeBots.Count)));
        }
    }

    private int ChooseSlotForJoin(string sessionToken)
    {
        // 1. Honor previous slot on SessionToken rejoin if available
        if (!string.IsNullOrWhiteSpace(sessionToken) &&
            _tokenLastSlot.TryGetValue(sessionToken, out int prevSlot) &&
            prevSlot >= 0 && prevSlot < MaxHumanSlots &&
            !_slots[prevSlot].HasHuman)
        {
            return prevSlot;
        }

        if (_elimination != null)
        {
            for (int i = 0; i < _elimination.Capacity; i++)
            {
                if (!_slots[i].HasHuman && !_elimination.ContainsPilot(_slots[i].ActorId)) return i;
            }
            return -1;
        }

        if (SessionMode == ServerSessionMode.EndlessAirspace)
        {
            for (int i = 0; i < MaxHumanSlots; i++)
            {
                if (!_slots[i].HasHuman) return i;
            }
            return -1;
        }

        // Domination 4v4 team auto-balance (0..3 Blue, 4..7 Red)
        int blueHumans = 0;
        int redHumans = 0;
        for (int i = 0; i < 4; i++) if (_slots[i].HasHuman) blueHumans++;
        for (int i = 4; i < 8; i++) if (_slots[i].HasHuman) redHumans++;

        bool preferBlue = blueHumans <= redHumans;
        int firstRangeStart = preferBlue ? 0 : 4;
        int secondRangeStart = preferBlue ? 4 : 0;

        for (int i = firstRangeStart; i < firstRangeStart + 4; i++)
        {
            if (!_slots[i].HasHuman) return i;
        }
        for (int i = secondRangeStart; i < secondRangeStart + 4; i++)
        {
            if (!_slots[i].HasHuman) return i;
        }
        return -1;
    }

    private void HandlePeerDisconnected(ENetPacketPeer peer, string reason)
    {
        _pendingHello.Remove(peer);
        if (!_peerToSlot.TryGetValue(peer, out int slotIdx))
        {
            return;
        }

        _peerToSlot.Remove(peer);
        RoomSlot slot = _slots[slotIdx];
        string oldCallsign = slot.Callsign;
        if (SessionMode == ServerSessionMode.CarrierBattle && slotIdx % 4 == 0)
        {
            ReleaseCarrierCaptain(slot);
            return;
        }
        _humanActorIds.Remove(slot.ActorId);
        RecordRoomElimination(slot.ActorId, -1, "do rời phòng");
        if (_elimination != null && !_elimination.ContainsPilot(slot.ActorId)) _tokenLastSlot.Remove(slot.SessionToken);

        if (slot.HumanAircraft != null)
        {
            if ((SessionMode is ServerSessionMode.Domination or ServerSessionMode.CarrierBattle) && _domSim?.IsMatchActive == true)
            {
                CaptureSlotMatchParticipant(slot);
            }
            if (_elimination != null) slot.HumanAircraft.SetEliminationAircraftActive(false);
            _combatSim?.UnregisterActor(slot.ActorId);
            if (IsInstanceValid(slot.HumanAircraft))
            {
                slot.HumanAircraft.CollisionLayer = 0;
                slot.HumanAircraft.QueueFree();
            }
            slot.HumanAircraft = null;
        }

        slot.Peer = null;
        slot.UsesApexAppearance = false;
        slot.UsesKittyAppearance = false;
        slot.ApprovedClass = AircraftClassId.FalconX;
        slot.PlayerAccountToken = string.Empty;
        slot.VerifiedPlayerId = null;
        slot.Callsign = string.Empty;
        slot.SessionToken = string.Empty;

        if (SessionMode != ServerSessionMode.CarrierBattle) RefreshBotFill();
        BroadcastRoster();
        BroadcastRoomState();
        if (SessionMode == ServerSessionMode.EndlessAirspace && _endlessSim != null && _peerToSlot.Count > 0)
        {
            BroadcastReliable(NetProtocol.WriteEndlessState(_endlessSim.BuildNetworkSnapshot(_peerToSlot.Count, _activeBots.Count)));
        }

        GD.Print($"[SERVER LEAVE] mode={SessionMode} '{oldCallsign}' freed Slot {slotIdx} ({reason}) | Humans={_peerToSlot.Count}/{MaxHumanSlots}, Bots={_activeBots.Count}");
    }

    private void SendWelcomeToSlot(ENetPacketPeer peer, RoomSlot slot)
    {
        if (SessionMode != ServerSessionMode.Domination)
        {
            byte[] modeBytes = NetProtocol.WriteSessionMode(SessionMode);
            peer.Send(0, modeBytes, (int)ENetPacketPeer.FlagReliable);
            TrackOutbound(modeBytes.Length);
        }

        byte[] welcome = NetProtocol.WriteWelcome(
            slot.SlotIndex,
            slot.ActorId,
            slot.TeamId,
            BuildRosterArray(),
            BuildWorldSnapshot());

        peer.Send(0, welcome, (int)ENetPacketPeer.FlagReliable);
        TrackOutbound(welcome.Length);

        byte[] cfgSync = NetProtocol.WriteMatchConfigSync(_lockedMatchConfig, BuildSlotClassPairs());
        peer.Send(0, cfgSync, (int)ENetPacketPeer.FlagReliable);
        TrackOutbound(cfgSync.Length);

        if (SessionMode == ServerSessionMode.EndlessAirspace && _endlessSim != null)
        {
            byte[] endlessState = NetProtocol.WriteEndlessState(_endlessSim.BuildNetworkSnapshot(_peerToSlot.Count, _activeBots.Count));
            peer.Send(0, endlessState, (int)ENetPacketPeer.FlagReliable);
            TrackOutbound(endlessState.Length);
        }

        _enet?.Flush();
    }

    private void BroadcastRoster()
    {
        BroadcastReliable(NetProtocol.WriteRoster(BuildRosterArray()));
        BroadcastReliable(NetProtocol.WriteMatchConfigSync(_lockedMatchConfig, BuildSlotClassPairs()));
        foreach (RoomSlot slot in _slots)
        {
            if (slot.HumanAircraft?.CombatState.Titanclaw != null) continue;
            BroadcastReliable(NetProtocol.WriteAircraftAppearance(false, slot.SlotIndex, slot.HasHuman && slot.UsesApexAppearance));
            if (slot.HasHuman && slot.UsesKittyAppearance)
                BroadcastReliable(NetProtocol.WriteExclusiveAppearance(false, slot.SlotIndex, (byte)AircraftClassId.KittyNeon));
        }
    }

    private (int ActorId, string Callsign)[] ConnectedPilots() => _slots.Where(slot => slot.HasHuman)
        .Select(slot => (slot.ActorId, slot.Callsign)).ToArray();

    private void BroadcastRoomState()
    {
        if (_elimination != null && _peerToSlot.Count > 0)
            BroadcastReliable(NetProtocol.WriteRoomState(_elimination.GetState(ConnectedPilots())));
    }

    private void RecordRoomElimination(int victimId, int attackerId, string reason)
    {
        if (_elimination?.Eliminate(victimId, attackerId, _serverTick) != true) return;
        string victim = _slots[victimId - 10].Callsign;
        string message = attackerId >= 10 && attackerId < 10 + _slots.Length && attackerId != victimId
            ? $"{_slots[attackerId - 10].Callsign} hạ {victim}"
            : $"{victim} bị loại {reason}";
        BroadcastReliable(NetProtocol.WriteRoomFeed(message));
        BroadcastRoomState();
    }

    private object RunRoomCommand(string action, string code, int capacity)
    {
        EliminationRoom room = _elimination!;
        if (action == "create")
        {
            if (room.Phase != RoomPhase.Closed) return new { ok = false, message = "Đã có một phòng. Hãy đóng phòng trước khi tạo phòng mới.", code = room.Code };
            if (capacity is < 2 or > NetProtocol.MaxRoomSlots) return new { ok = false, message = "Giới hạn phải từ 2 đến 8 phi công." };
            room.Open(capacity, CustomMatchDurationSeconds);
        }
        else if (room.Phase == RoomPhase.Closed || code != room.Code)
        {
            return new { ok = false, message = "Phòng đã đóng hoặc mã phòng không đúng." };
        }
        else if (action == "start")
        {
            if (room.Phase != RoomPhase.Waiting) return new { ok = false, message = "Chỉ có thể bắt đầu khi phòng đang chờ." };
            if (_peerToSlot.Count < 2) return new { ok = false, message = "Cần ít nhất 2 phi công để bắt đầu." };
            RefreshLockedMatchConfig();
            room.Start(ConnectedPilots());
            _combatSim!.ClearProjectiles();
            foreach (RoomSlot slot in _slots)
            {
                if (slot.HumanAircraft != null)
                {
                    slot.HumanAircraft.ApplyAircraftSpec(_lockedMatchConfig.Get(slot.ApprovedClass));
                    slot.HumanAircraft.SetEliminationAircraftActive(true);
                    if (!IsOrbital) slot.HumanAircraft.BeginRunwayDeparture(LaunchAirfields.ForPlayer(slot.SlotIndex));
                }
            }
            BroadcastReliable(NetProtocol.WriteMatchConfigSync(_lockedMatchConfig, BuildSlotClassPairs()));
            BroadcastRoomState();
        }
        else if (action == "close")
        {
            BroadcastReliable(NetProtocol.WriteSimple(NetMsgType.S2C_RoomClosed));
            room.Close();
            foreach (ENetPacketPeer peer in _peerToSlot.Keys.ToArray())
            {
                HandlePeerDisconnected(peer, "room closed");
                peer.PeerDisconnectLater(0);
            }
            _tokenLastSlot.Clear();
            _combatSim!.ClearProjectiles();
            return new { ok = true, code, port = Port, phase = "closed", isLocked = false };
        }
        else if (action is "lock" or "unlock") room.IsLocked = action == "lock";
        else if (action != "status") return new { ok = false, message = "Lệnh quản trị không hợp lệ." };

        RoomState state = room.GetState(ConnectedPilots());
        return new
        {
            ok = true, code = room.Code, port = Port, phase = state.Phase.ToString().ToLowerInvariant(),
            players = _peerToSlot.Count, capacity = state.Capacity, secondsLeft = Mathf.CeilToInt(state.SecondsLeft),
            winnerActorId = state.WinnerActorId, standings = state.Standings, isLocked = room.IsLocked
        };
    }

    private Transform3D GetEliminationSpawn(ServerPlayerAircraft pilot)
    {
        if (!IsOrbital) return LaunchAirfields.ForPlayer(pilot.SlotIndex).Sample(out _);
        float angle = Mathf.Tau * pilot.SlotIndex / NetProtocol.MaxRoomSlots;
        Vector3 center = new(0, 520, 0);
        Vector3 position = center + new Vector3(Mathf.Cos(angle) * 1800, 0, Mathf.Sin(angle) * 1800);
        return new Transform3D(Basis.LookingAt((center - position).Normalized()), position);
    }

    private void BroadcastReliable(byte[] payload)
    {
        if (_enet == null || _peerToSlot.Count == 0) return;

        if (_elimination == null) _enet.Broadcast(0, payload, (int)ENetPacketPeer.FlagReliable);
        else foreach (ENetPacketPeer peer in _peerToSlot.Keys) peer.Send(0, payload, (int)ENetPacketPeer.FlagReliable);
        _enet.Flush();
        TrackOutbound((long)payload.Length * _peerToSlot.Count);
    }

    private void BroadcastUnreliable(byte[] payload)
    {
        if (_enet == null || _peerToSlot.Count == 0) return;

        _enet.Broadcast(1, payload, (int)ENetPacketPeer.FlagUnsequenced);
        _enet.Flush();
        TrackOutbound((long)payload.Length * _peerToSlot.Count);
    }

    private void BroadcastWorldSnapshots()
    {
        if (_enet == null || _peerToSlot.Count == 0) return;

        WorldSnapshotPacket fullSnap = BuildWorldSnapshot();

        if (!EnableDistantEntityThrottle || SessionMode != ServerSessionMode.EndlessAirspace)
        {
            byte[] bytes = NetProtocol.WriteSnapshot(fullSnap);
            if (_elimination == null) _enet.Broadcast(1, bytes, (int)ENetPacketPeer.FlagUnsequenced);
            else foreach (ENetPacketPeer peer in _peerToSlot.Keys) peer.Send(1, bytes, (int)ENetPacketPeer.FlagUnsequenced);
            _enet.Flush();
            TrackOutbound((long)bytes.Length * _peerToSlot.Count, snapshotPackets: _peerToSlot.Count);
            return;
        }

        // Distant-Entity Throttling: local + near actors (<= DistantEntityRangeMeters) at 30 Hz, far actors at 10 Hz (every 3rd snapshot)
        bool includeDistantThisSnap = (_snapshotSeq % 3) == 0;
        float rangeSq = DistantEntityRangeMeters * DistantEntityRangeMeters;

        WorldSnapshotPacket peerSnap = new()
        {
            ServerTick = fullSnap.ServerTick,
            RemainingSeconds = fullSnap.RemainingSeconds,
            BlueScore = fullSnap.BlueScore,
            RedScore = fullSnap.RedScore,
            Outcome = fullSnap.Outcome,
            Zones = fullSnap.Zones,
            Missiles = fullSnap.Missiles,
            RocketCatalogVersion = fullSnap.RocketCatalogVersion
        };

        foreach (var kv in _peerToSlot)
        {
            ENetPacketPeer peer = kv.Key;
            RoomSlot ownerSlot = _slots[kv.Value];
            Vector3 refPos = ownerSlot.HumanAircraft?.GlobalPosition ?? Vector3.Zero;

            peerSnap.Actors.Clear();
            foreach (ActorNetState a in fullSnap.Actors)
            {
                if (includeDistantThisSnap ||
                    a.ActorId == ownerSlot.ActorId ||
                    !a.IsAlive ||
                    a.Position.DistanceSquaredTo(refPos) <= rangeSq)
                {
                    peerSnap.Actors.Add(a);
                }
            }

            peerSnap.Lasers.Clear();
            foreach (LaserBeamSample beam in fullSnap.Lasers)
            {
                Vector3 span = beam.Endpoint - beam.Origin;
                float along = Mathf.Clamp((refPos - beam.Origin).Dot(span) / Mathf.Max(1f, span.LengthSquared()), 0f, 1f);
                if (beam.ActorId == ownerSlot.ActorId || (beam.Origin + span * along).DistanceSquaredTo(refPos) <= rangeSq)
                    peerSnap.Lasers.Add(beam);
            }

            byte[] bytes = NetProtocol.WriteSnapshot(peerSnap);
            peer.Send(1, bytes, (int)ENetPacketPeer.FlagUnsequenced);
            TrackOutbound(bytes.Length, snapshotPackets: 1);
        }
        _enet.Flush();
    }

    private void TrackOutbound(long totalBytesSentAcrossPeers, long snapshotPackets = 0)
    {
        _windowOutboundBytes += totalBytesSentAcrossPeers;
        _windowSnapshotPackets += snapshotPackets;
        _totalOutboundBytes += totalBytesSentAcrossPeers;
        _totalSnapshotPackets += snapshotPackets;
    }

    private void RecordTickMetrics(double tickMs, float dt)
    {
        _tickMsSamples.Add(tickMs);
        if (_totalTickMsSamples.Count < 8192)
        {
            _totalTickMsSamples.Add(tickMs);
        }

        _metricsWindowSeconds += dt;
        _windowPeerSecondsSamples += _peerToSlot.Count;
        if (_peerToSlot.Count > 0)
        {
            _totalActiveSeconds += dt;
            _totalPeerTicks += _peerToSlot.Count;
        }

        if (MetricsLogIntervalSeconds > 0.0f && _metricsWindowSeconds >= MetricsLogIntervalSeconds)
        {
            EmitMetricsSummary("WINDOW");
            _tickMsSamples.Clear();
            _metricsWindowSeconds = 0.0;
            _windowOutboundBytes = 0;
            _windowSnapshotPackets = 0;
            _windowPeerSecondsSamples = 0;
        }
    }

    private void EmitMetricsSummary(string label)
    {
        if (label == "FINAL")
        {
            if (_finalMetricsPrinted) return;
            _finalMetricsPrinted = true;
        }
        List<double> samples = label == "FINAL" ? _totalTickMsSamples : _tickMsSamples;
        if (samples.Count == 0) return;

        double[] sorted = samples.ToArray();
        Array.Sort(sorted);
        double avgMs = sorted.Average();
        double p95Ms = sorted[Mathf.Clamp((int)(sorted.Length * 0.95), 0, sorted.Length - 1)];
        double maxMs = sorted[^1];

        double elapsed = label == "FINAL" ? Math.Max(0.1, _totalActiveSeconds) : Math.Max(0.1, _metricsWindowSeconds);
        long outBytes = label == "FINAL" ? _totalOutboundBytes : _windowOutboundBytes;
        long snapPkts = label == "FINAL" ? _totalSnapshotPackets : _windowSnapshotPackets;
        double avgHumans = label == "FINAL"
            ? (_totalPeerTicks / Math.Max(1.0, _totalActiveSeconds * 60.0))
            : (_windowPeerSecondsSamples / Math.Max(1.0, samples.Count));

        double totalKbps = (outBytes / 1024.0) / elapsed;
        double perClientKbps = avgHumans > 0.05 ? totalKbps / avgHumans : 0.0;
        double avgSnapBytes = snapPkts > 0 ? (double)outBytes / snapPkts : 0.0;
        double staticMemMb = OS.GetStaticMemoryUsage() / (1024.0 * 1024.0);

        GD.Print(
            $"[SERVER METRICS {label}] mode={SessionMode} throttle={EnableDistantEntityThrottle} " +
            $"humans={_peerToSlot.Count} (avg={avgHumans:F1}, peak={_peakHumans}) bots={_activeBots.Count} | " +
            $"tick_avg={avgMs:F3}ms tick_p95={p95Ms:F3}ms tick_max={maxMs:F3}ms | " +
            $"out_per_client={perClientKbps:F2}KB/s total_out={totalKbps:F2}KB/s avg_pkt={avgSnapBytes:F0}B | " +
            $"static_mem={staticMemMb:F1}MB");
    }

    private SlotRosterEntry[] BuildRosterArray()
    {
        if (SessionMode == ServerSessionMode.EndlessAirspace)
        {
            List<SlotRosterEntry> active = new(_peerToSlot.Count + _activeBots.Count);
            for (int i = 0; i < _slots.Length; i++)
            {
                RoomSlot s = _slots[i];
                bool occupied = s.HumanAircraft != null || s.HasBot;
                if (!occupied) continue;
                active.Add(new SlotRosterEntry(
                    (byte)s.SlotIndex,
                    (byte)s.TeamId,
                    s.ActorId,
                    true,
                    s.HasBot && !s.HasHuman,
                    s.Callsign));
            }
            return active.ToArray();
        }

        SlotRosterEntry[] arr = new SlotRosterEntry[_slots.Length];
        for (int i = 0; i < _slots.Length; i++)
        {
            RoomSlot s = _slots[i];
            bool occupied = s.HumanAircraft != null || s.HasBot;
            arr[i] = new SlotRosterEntry(
                (byte)s.SlotIndex,
                (byte)s.TeamId,
                s.ActorId,
                occupied,
                s.HasBot && !s.HasHuman,
                s.Callsign);
        }
        return arr;
    }

    private WorldSnapshotPacket BuildWorldSnapshot()
    {
        WorldSnapshotPacket snap = new()
        {
            ServerTick = _serverTick,
            RemainingSeconds = SessionMode == ServerSessionMode.EndlessAirspace
                ? (_endlessSim?.SessionElapsedSeconds ?? 0.0f)
                : (_domSim?.RemainingSeconds ?? 0.0f),
            BlueScore = _domSim?.BlueScore ?? 0,
            RedScore = _domSim?.RedScore ?? 0,
            Outcome = SessionMode == ServerSessionMode.EndlessAirspace
                ? MatchOutcome.InProgress
                : (_domSim?.Outcome ?? MatchOutcome.InProgress)
        };

        if ((SessionMode is ServerSessionMode.Domination or ServerSessionMode.CarrierBattle) && _domSim != null)
        {
            snap.Zones = new ZoneNetState[_domSim.Zones.Count];
            for (int i = 0; i < _domSim.Zones.Count; i++)
            {
                CaptureZoneState z = _domSim.Zones[i];
                snap.Zones[i] = new ZoneNetState(
                    z.Id,
                    (byte)z.OwnerTeam,
                    (byte)z.CapturingTeam,
                    z.CaptureProgress01,
                    z.IsContested,
                    (byte)z.BluePlanesInZone,
                    (byte)z.RedPlanesInZone);
            }
        }

        for (int i = 0; i < _slots.Length; i++)
        {
            RoomSlot s = _slots[i];
            if (s.HumanAircraft != null)
            {
                ServerPlayerAircraft p = s.HumanAircraft;
                CombatantState cs = p.CombatState;
                if (cs.IsAlive && p.OnlineLaserSample is { } beam) snap.Lasers.Add(beam);
                snap.Actors.Add(new ActorNetState
                {
                    ActorId = p.ActorId,
                    SlotIndex = (byte)s.SlotIndex,
                    TeamId = (byte)s.TeamId,
                    IsBot = false,
                    IsAlive = cs.IsAlive,
                    Callsign = s.Callsign,
                    LastProcessedInputSeq = p.LastAcceptedInputSeq,
                    Position = p.GlobalPosition,
                    Rotation = p.GlobalBasis.Orthonormalized().GetRotationQuaternion(),
                    Velocity = p.Velocity,
                    Throttle = p.Flight.Throttle,
                    CurrentSpeed = p.Flight.CurrentSpeed,
                    BoostEnergy = p.Flight.BoostEnergy,
                    IsBoosting = p.Flight.IsBoosting,
                    Departure = p.Flight.Departure,
                    CarrierBoarding = p.CarrierBoarding,
                    Titanclaw = cs.Titanclaw?.Timers,
                    Health = cs.Health,
                    Shield = cs.Shield,
                    IsShieldOvercharged = cs.AbilityActiveTimer > 0.0f,
                    RespawnTimer = cs.RespawnTimer,
                    MissileCharges = (byte)Mathf.Max(0, cs.MissileCharges),
                    MissileRechargeTimer = cs.MissileRechargeTimer,
                    ShieldCooldownTimer = cs.ShieldAbilityCooldownTimer,
                    LockTargetId = cs.CandidateTargetId,
                    LockProgress01 = cs.LockProgress01,
                    IncomingMissileCount = (byte)Mathf.Clamp(cs.IncomingMissileCount, 0, 255),
                    Kills = (ushort)Mathf.Max(0, cs.Kills),
                    Deaths = (ushort)Mathf.Max(0, cs.Deaths)
                });
            }
            else if (s.HasBot && s.BotAircraft != null)
            {
                BotAircraft b = s.BotAircraft;
                CombatantState cs = b.CombatState;
                snap.Actors.Add(new ActorNetState
                {
                    ActorId = b.ActorId,
                    SlotIndex = (byte)s.SlotIndex,
                    TeamId = (byte)s.TeamId,
                    IsBot = true,
                    IsAlive = cs.IsAlive,
                    Callsign = s.Callsign,
                    LastProcessedInputSeq = 0,
                    Position = b.GlobalPosition,
                    Rotation = b.GlobalBasis.Orthonormalized().GetRotationQuaternion(),
                    Velocity = b.Velocity,
                    Throttle = b.Flight.Throttle,
                    CurrentSpeed = b.Flight.CurrentSpeed,
                    BoostEnergy = b.Flight.BoostEnergy,
                    IsBoosting = b.Flight.IsBoosting,
                    Health = cs.Health,
                    Shield = cs.Shield,
                    IsShieldOvercharged = cs.AbilityActiveTimer > 0.0f,
                    RespawnTimer = cs.RespawnTimer,
                    MissileCharges = (byte)Mathf.Max(0, cs.MissileCharges),
                    MissileRechargeTimer = cs.MissileRechargeTimer,
                    ShieldCooldownTimer = cs.ShieldAbilityCooldownTimer,
                    LockTargetId = cs.CandidateTargetId,
                    LockProgress01 = cs.LockProgress01,
                    IncomingMissileCount = (byte)Mathf.Clamp(cs.IncomingMissileCount, 0, 255),
                    Kills = (ushort)Mathf.Max(0, cs.Kills),
                    Deaths = (ushort)Mathf.Max(0, cs.Deaths)
                });
            }
        }

        if (_combatSim != null)
        {
            foreach (MissileInstance m in _combatSim.ActiveMissiles)
            {
                if (m.Active)
                {
                    if (snap.Missiles.Count == byte.MaxValue) break;
                    snap.Missiles.Add(new MissileNetState(m.Id, m.Position, m.Direction, m.VisualAircraftClass, m.Age, m.VisualLaunchUp));
                }
            }
        }

        snap.RocketCatalogVersion = _rocketCatalogVersion;
        return snap;
    }
}
