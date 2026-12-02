using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using SkyBattle3D.Combat;
using SkyBattle3D.Domination;
using SkyBattle3D.Endless;
using SkyBattle3D.Flight;
using SkyBattle3D.World;

namespace SkyBattle3D.Network;

/// <summary>Owns the authoritative gameplay state for one session in a dedicated worker.</summary>
internal sealed partial class MatchSession : IDisposable
{
    private readonly DedicatedServerNode _node;
    private readonly NetworkGateway _network;
    private readonly SharedResourceCache _resources;
    private readonly CombatSimulation _combatSim;
    private readonly DominationSimulation _domSim;
    private readonly EndlessAirspaceSimulation _endlessSim;
    private readonly AzureServerOperations? _operations;
    private readonly EliminationRoom? _elimination;
    private readonly bool _titanclawEnabled;
    private readonly float? _customSupplyDuration;
    private readonly float? _customSupplyCooldown;
    private readonly bool _duplicateResultTestFlag;
    private readonly Action<ENetPacketPeer, byte[]> _onPacket;
    private readonly Action<ENetPacketPeer, string, bool> _onDisconnect;
    private readonly Func<PendingJoin, bool> _canAdmit;
    private readonly Action<ENetPacketPeer, PendingJoin, ServerJoinVerification> _admit;
    private readonly Func<RoomControl.Command, object?> _executeRoomCommand;
    private Task<(AircraftConfigSnapshot? Aircraft, int? Rockets)>? _configLoading;
    private RoomControl.Command? _configCommand;
    private bool _initialStart;
    private bool _replayRequested;

    internal MatchSession(DedicatedServerNode node, NetworkGateway network, SharedResourceCache resources,
        CombatSimulation combat, DominationSimulation domination, EndlessAirspaceSimulation endless,
        AzureServerOperations? operations, bool titanclawEnabled, float? supplyDuration,
        float? supplyCooldown, bool duplicateResultTest, SurvivalTuning? survivalTuning)
    {
        _node = node;
        _network = network;
        _resources = resources;
        _combatSim = combat;
        _domSim = domination;
        _endlessSim = endless;
        _operations = operations;
        _elimination = node.SessionMode == ServerSessionMode.Elimination ? new EliminationRoom() : null;
        _survival = survivalTuning == null ? null : new SurvivalEcosystem(combat, survivalTuning);
        _titanclawEnabled = titanclawEnabled;
        _customSupplyDuration = supplyDuration;
        _customSupplyCooldown = supplyCooldown;
        _duplicateResultTestFlag = duplicateResultTest;
        _onPacket = HandlePacketFromPeer;
        _onDisconnect = HandlePeerDisconnected;
        _canAdmit = CanAdmit;
        _admit = AdmitVerifiedPeer;
        _executeRoomCommand = RunRoomCommand;
        InitializeRoomSlots();
    }

    internal void Start()
    {
        BindSimulationEvents();
        if (SessionMode is ServerSessionMode.Domination or ServerSessionMode.CarrierBattle &&
            !BackendEconomyClient.IsBackendDisabledByCli())
        {
            string directory = ProjectSettings.GlobalizePath($"user://server-results/{Port}");
            _matchResults = new MatchResultOutbox(directory, BackendEconomyClient.SubmitDominationMatchResultAsync);
        }

        if (SessionMode != ServerSessionMode.Elimination)
        {
            _initialStart = true;
            _configLoading = _resources.Load(useDefaultAircraft: _survival != null);
        }
    }

    public void Dispose()
    {
        UnbindSimulationEvents();
        _survival?.Dispose();
        EmitMetricsSummary("FINAL");
    }

    private int Port => _node.Port;
    private ServerSessionMode SessionMode => _node.SessionMode;
    private bool BotFillEnabled => _node.BotFillEnabled;
    private float CustomMatchDurationSeconds => _node.CustomMatchDurationSeconds;
    private int MaxHumanSlots { get => _node.MaxHumanSlots; set => _node.MaxHumanSlots = value; }
    private int EndlessPatrolBotCount => _node.EndlessPatrolBotCount;
    private bool EnableDistantEntityThrottle => _node.EnableDistantEntityThrottle;
    private float DistantEntityRangeMeters => _node.DistantEntityRangeMeters;
    private float MetricsLogIntervalSeconds => _node.MetricsLogIntervalSeconds;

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
        public AircraftClassId SurvivalSkin = AircraftClassId.FalconX;
        public string PlayerAccountToken = string.Empty;
        public string? VerifiedPlayerId;
        public bool SupportsResume;
        public ulong ResumeUntil;
        public uint CombatVisualWindow;
        public int CombatVisualsSent;

        public bool HasHuman => (Peer != null || ResumeUntil != 0) && HumanAircraft != null;
        public bool HasBot => BotAircraft != null;
    }

    private string ProtocolVersion => BattleMaps.Protocol(SessionMode);

    private RoomSlot[] _slots = Array.Empty<RoomSlot>();
    private const ulong ResumeGraceMs = 90_000;
    private readonly string _endlessInstanceId = Guid.NewGuid().ToString("N");
    private string ActiveMatchId => SessionMode switch
    {
        ServerSessionMode.Elimination when _elimination?.Phase is RoomPhase.Waiting or RoomPhase.Playing => _elimination.Code,
        ServerSessionMode.EndlessAirspace or ServerSessionMode.OpenSurvival => _endlessInstanceId,
        ServerSessionMode.Domination or ServerSessionMode.CarrierBattle when _domSim?.IsMatchActive == true => _currentMatchId,
        _ => string.Empty
    };
    internal string RoomMatchId => ActiveMatchId;
    internal bool RoomAcceptingPlayers => !_initialStart && _operations?.ShuttingDown != true && ActiveMatchId.Length != 0;
    internal string[] RoomOccupants(bool captains) => _slots
        .Where(slot => slot.HasHuman && slot.VerifiedPlayerId != null &&
            captains == (SessionMode == ServerSessionMode.CarrierBattle && slot.SlotIndex % 4 == 0))
        .Select(slot => slot.VerifiedPlayerId!).Distinct(StringComparer.Ordinal).ToArray();
    private readonly Dictionary<string, int> _tokenLastSlot = new();
    private readonly HashSet<int> _humanActorIds = new();
    private readonly List<BotAircraft> _activeBots = new(16);

    private uint _serverTick;
    private uint _snapshotSeq;
    private readonly SpatialBuckets<ActorNetState> _replicatedActors = new(1024f);
    private readonly Dictionary<int, int> _replicatedActorIndices = new();
    private readonly List<int> _inactiveActorIndices = new();
    private readonly List<int> _replicationCandidates = new();

    // Versioned Aircraft Stats & Match Economy Tracking
    private AircraftConfigSnapshot _lockedMatchConfig = AircraftCatalog.DefaultSnapshot;
    private string _currentMatchId = string.Empty;
    private string _currentMatchStartedUtc = string.Empty;
    private readonly Dictionary<string, MatchPlayerResultPayload> _matchParticipantSnapshots = new();
    private MatchResultOutbox? _matchResults;
    private Task? _matchResultFlush;
    private ulong _nextResultFlush;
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

    internal void Tick(float dt, RoomControl? roomControl)
    {
        if (_initialStart)
        {
            if (!TryLockMatchConfig()) return;
            _initialStart = false;
            if (SessionMode == ServerSessionMode.EndlessAirspace) StartEndlessAuthoritativeSession();
            else if (_survival != null) StartOpenSurvival();
            else StartNewAuthoritativeMatch();
        }

        long tickStartStamp = Stopwatch.GetTimestamp();

        _serverTick++;

        _network.Poll(_operations, _elimination != null || _survival != null, _onPacket, _onDisconnect);
        long afterReceive = _survival != null ? Stopwatch.GetTimestamp() : 0;
        _network.CompletePendingJoins(_canAdmit, _admit, survival: _survival != null);
        long afterAdmit = _survival != null ? Stopwatch.GetTimestamp() : 0;
        if (_replayRequested && TryLockMatchConfig())
        {
            _replayRequested = false;
            StartNewAuthoritativeMatch();
        }
        ulong now = Time.GetTicksMsec();
        FlushMatchResults(now);
        int reconnecting = 0;
        foreach (RoomSlot slot in _slots)
        {
            if (slot.ResumeUntil == 0) continue;
            if (now >= slot.ResumeUntil || ActiveMatchId.Length == 0) ReleaseDisconnectedSlot(slot, "rejoin window ended");
            else reconnecting++;
        }
        _network.ExpireHandshakes(now);
        _operations?.Step(now, _network.PlayerCount, _network.PendingCount + reconnecting);
        roomControl?.Poll(_executeRoomCommand);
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
            ServerSessionMode.EndlessAirspace or ServerSessionMode.OpenSurvival => true,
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

        long afterFlight = _survival != null ? Stopwatch.GetTimestamp() : 0;
        StepOpenSurvival(dt, reconnecting);
        FlushSurvivalRoster();
        long beforeSnapshots = _survival != null ? Stopwatch.GetTimestamp() : 0;

        // Broadcast authoritative world snapshots at 30 Hz (every 2 physics ticks at 60 Hz)
        if (_serverTick % 2 == 0 && _network.PlayerCount > 0)
        {
            _snapshotSeq++;
            BroadcastWorldSnapshots();
        }

        // In Endless Airspace, broadcast lightweight zone & supply-drop state at 4 Hz (every 15 ticks)
        if (SessionMode == ServerSessionMode.EndlessAirspace && _serverTick % 15 == 0 && _network.PlayerCount > 0 && _endlessSim != null)
        {
            byte[] endlessBytes = NetProtocol.WriteEndlessState(_endlessSim.BuildNetworkSnapshot(_network.PlayerCount, _activeBots.Count));
            BroadcastUnreliable(endlessBytes);
        }

        long tickEnd = Stopwatch.GetTimestamp();
        double tickMs = Stopwatch.GetElapsedTime(tickStartStamp, tickEnd).TotalMilliseconds;
        if (_survival != null && MetricsLogIntervalSeconds > 0 && tickMs >= 40)
            LogSlowSurvivalTick(tickStartStamp, afterReceive, afterAdmit, afterFlight, beforeSnapshots, tickEnd);
        RecordTickMetrics(tickMs, dt);
    }

    private void InitializeRoomSlots()
    {
        if (_survival != null)
        {
            _slots = Enumerable.Range(0, MaxHumanSlots + SurvivalProtocol.ConvoyCount * SurvivalTuning.MaxEscortsPerConvoy)
                .Select(i => new RoomSlot
                {
                    SlotIndex = i,
                    TeamId = i < MaxHumanSlots ? i + 1 : SurvivalProtocol.ConvoyTeam((SurvivalConvoyKind)((i - MaxHumanSlots) / SurvivalTuning.MaxEscortsPerConvoy)),
                    IsDedicatedBotSlot = i >= MaxHumanSlots
                }).ToArray();
            return;
        }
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

    private void BindSimulationEvents()
    {
        _combatSim.GunShotFired += OnGunShotFired;
        _combatSim.DamageApplied += OnDamageApplied;
        _combatSim.ActorExploded += OnActorExploded;
        _combatSim.MissileLaunched += OnMissileLaunched;
        _combatSim.MissileDetonated += OnMissileDetonated;
        _domSim.MatchEnded += OnMatchEnded;
        _endlessSim.SupplyDropSpawned += OnSupplyDropSpawned;
        _endlessSim.SupplyDropClaimed += OnSupplyDropClaimed;
        _endlessSim.SupplyDropExpired += OnSupplyDropExpired;
    }

    private void UnbindSimulationEvents()
    {
        _combatSim.GunShotFired -= OnGunShotFired;
        _combatSim.DamageApplied -= OnDamageApplied;
        _combatSim.ActorExploded -= OnActorExploded;
        _combatSim.MissileLaunched -= OnMissileLaunched;
        _combatSim.MissileDetonated -= OnMissileDetonated;
        _domSim.MatchEnded -= OnMatchEnded;
        _endlessSim.SupplyDropSpawned -= OnSupplyDropSpawned;
        _endlessSim.SupplyDropClaimed -= OnSupplyDropClaimed;
        _endlessSim.SupplyDropExpired -= OnSupplyDropExpired;
    }

    private void OnGunShotFired(int shooterId, Vector3 pos, Vector3 vel) =>
        SendCombatEvent(NetProtocol.WriteGunShotEvent(shooterId, pos, vel), pos, shooterId, cosmetic: true);

    private void OnDamageApplied(DamageEvent ev)
    {
        NoteCarrierAttack(ev);
        _survival?.NoteScoutAttack(ev);
        _survival?.NoteBotAttack(ev);
        if (ev.Weapon != WeaponKind.Laser || ev.ShieldJustBroke || ev.VictimDestroyed || _serverTick % 6u == 0u)
            SendCombatEvent(NetProtocol.WriteDamageEvent(ev), ev.HitPoint, ev.AttackerId, ev.VictimId);
        if (ev.VictimDestroyed) RecordRoomElimination(ev.VictimId, ev.AttackerId, "do va chạm");
    }

    private void OnActorExploded(int actorId, Vector3 pos)
    {
        _survival?.OnDestroyed(actorId, pos);
        SendCombatEvent(NetProtocol.WriteExplosionEvent(actorId, pos), pos, actorId);
    }

    private void OnMissileLaunched(int ownerId, Vector3 position) =>
        SendCombatEvent(NetProtocol.WriteMissileLaunchedEvent(ownerId, position), position, ownerId, cosmetic: true);

    private void OnMissileDetonated(Vector3 pos, bool hitActor) =>
        SendCombatEvent(NetProtocol.WriteMissileDetonatedEvent(pos, hitActor), pos, cosmetic: true);

    private void OnMatchEnded(MatchOutcome outcome)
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
            if (_matchResults != null)
            {
                string payload = BackendEconomyClient.SerializeDominationMatchResult(
                    matchId, ver, outStr, blue, red, durSec, startUtc, endUtc, participants);
                try
                {
                    _matchResults.Save(matchId, payload);
                    _nextResultFlush = 0;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    GD.PrintErr($"[SERVER ECONOMY] Could not queue result {matchId}: {error.Message}");
                }
            }
        }
    }

    private void OnSupplyDropSpawned(SupplyDropState drop)
    {
        GD.Print($"[ENDLESS SUPPLY] Spawned Crate #{drop.EventId} at {drop.Position} (duration={drop.RemainingSeconds:F0}s)");
        BroadcastReliable(NetProtocol.WriteEndlessEvent(EndlessNetEventKind.SupplySpawned, drop.EventId, -1, string.Empty, drop.Position));
        BroadcastReliable(NetProtocol.WriteEndlessState(_endlessSim.BuildNetworkSnapshot(_network.PlayerCount, _activeBots.Count)));
    }

    private void OnSupplyDropClaimed(SupplyDropState drop, ICombatActor winner)
    {
        GD.Print($"[ENDLESS SUPPLY] Crate #{drop.EventId} CLAIMED by '{winner.DisplayName}' (ActorId={winner.ActorId})! TotalClaims={drop.TotalClaims}");
        BroadcastReliable(NetProtocol.WriteEndlessEvent(EndlessNetEventKind.SupplyClaimed, drop.EventId, winner.ActorId, winner.DisplayName, drop.Position));
        BroadcastReliable(NetProtocol.WriteEndlessState(_endlessSim.BuildNetworkSnapshot(_network.PlayerCount, _activeBots.Count)));
    }

    private void OnSupplyDropExpired(SupplyDropState drop)
    {
        GD.Print($"[ENDLESS SUPPLY] Crate #{drop.EventId} expired without claim. Next drop in {drop.RemainingSeconds:F0}s.");
        BroadcastReliable(NetProtocol.WriteEndlessEvent(EndlessNetEventKind.SupplyExpired, drop.EventId, -1, string.Empty, drop.Position));
        BroadcastReliable(NetProtocol.WriteEndlessState(_endlessSim.BuildNetworkSnapshot(_network.PlayerCount, _activeBots.Count)));
    }

    private bool TryLockMatchConfig()
    {
        if (_configLoading is not { IsCompleted: true } load) return false;
        _configLoading = null;
        var snapshot = _resources.Publish(load.IsCompletedSuccessfully ? load.Result : default);
        if (load.IsFaulted)
            GD.PrintErr($"[SERVER CONFIG] Using cached configuration: {load.Exception?.GetBaseException().Message}");
        _rocketCatalogVersion = snapshot.RocketVersion;
        _lockedMatchConfig = _survival != null ? AircraftCatalog.DefaultSnapshot : snapshot.Aircraft;
        GD.Print($"[SERVER CONFIG LOCKED] mode={SessionMode} configVersion=v{_lockedMatchConfig.VersionNumber}");
        return true;
    }

    private void CaptureSlotMatchParticipant(RoomSlot slot)
    {
        if (slot.HumanAircraft == null) return;
        string? key = slot.VerifiedPlayerId;
        if (string.IsNullOrWhiteSpace(key)) return;

        string acCode = _lockedMatchConfig.Get(slot.ApprovedClass).CodeId;
        _matchParticipantSnapshots[key] = new MatchPlayerResultPayload(
            null,
            slot.VerifiedPlayerId,
            slot.Callsign,
            slot.TeamId,
            acCode,
            slot.HumanAircraft.CombatState.Kills,
            slot.HumanAircraft.CombatState.Deaths);
    }

    private void FlushMatchResults(ulong now)
    {
        if (_matchResultFlush?.IsFaulted == true)
        {
            GD.PrintErr($"[SERVER ECONOMY] Could not flush pending results: {_matchResultFlush.Exception?.GetBaseException().Message}");
            _matchResultFlush = null;
        }
        if (_matchResults is not { } outbox || _matchResultFlush is { IsCompleted: false } || now < _nextResultFlush)
            return;
        _nextResultFlush = now + 10_000;
        _matchResultFlush = Task.Run(() => outbox.FlushAsync(_duplicateResultTestFlag));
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
        List<(byte, byte)> list = new(_network.PlayerCount);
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

        foreach (RoomSlot slot in _slots)
            if (slot.ResumeUntil != 0) ReleaseDisconnectedSlot(slot, "match restarted");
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
                else slot.HumanAircraft.BeginRunwayDeparture(LaunchAirfields.ForTeam(slot.TeamId, slot.SlotIndex % 4));
            }
        }

        if (SessionMode != ServerSessionMode.CarrierBattle) RefreshBotFill();
        foreach (RoomSlot slot in _slots)
            slot.BotAircraft?.BeginRunwayDeparture(LaunchAirfields.ForTeam(slot.TeamId, slot.SlotIndex % 4));
        BroadcastReliable(NetProtocol.WriteMatchResetEvent(_serverTick, _currentMatchId));
        BroadcastRoster();
        GD.Print($"[SERVER] Match started matchId={_currentMatchId} config=v{_lockedMatchConfig.VersionNumber} (duration={CustomMatchDurationSeconds:F0}s, humans={_network.PlayerCount}, bots={_activeBots.Count}).");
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
        bot.CustomRespawnLocator = _ => EndlessAirspaceSimulation.GetBotPatrolSpawnTransform(botIndex);
        _node.AddChild(bot);

        Transform3D spawnXf = EndlessAirspaceSimulation.GetBotPatrolSpawnTransform(botIndex);
        Vector3 patrolHub = botIndex % 2 == 0
            ? _endlessSim!.Zones[1].WorldCenter + new Vector3(0, 175, 0)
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
        _node.AddChild(bot);

        Transform3D spawnXf = _domSim.GetBattlefieldSpawn(slot.TeamId, slot.SlotIndex % 4);
        bot.Initialize(
            _combatSim,
            fixedPrimaryEnemy: null,
            actorId: slot.ActorId,
            callsign: callsign,
            spawnTransform: spawnXf,
            patrolAnchor: DominationSimulation.ZoneACenter + new Vector3(0, 155, 0),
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
        if (GodotObject.IsInstanceValid(slot.BotAircraft))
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
                        _network.TryGetSlot(peer, out int slotIdx))
                    {
                        ClientInputPacket input = NetProtocol.ReadInput(br);
                        _slots[slotIdx].HumanAircraft?.AcceptClientInput(input);
                    }
                    break;

                case NetMsgType.C2S_AircraftAppearance when SessionMode is not (ServerSessionMode.CarrierBattle or ServerSessionMode.OpenSurvival):
                    _ = br.ReadInt32(); // The authenticated peer determines its own slot.
                    bool apex = br.ReadBoolean();
                    if (_network.TryGetSlot(peer, out int appearanceSlot) &&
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

                case NetMsgType.C2S_ExclusiveAppearance when SessionMode is not (ServerSessionMode.CarrierBattle or ServerSessionMode.OpenSurvival):
                    _ = br.ReadInt32();
                    byte exclusive = br.ReadByte();
                    if (exclusive == (byte)AircraftClassId.KittyNeon &&
                        _network.TryGetSlot(peer, out int exclusiveSlot) &&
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
                        _network.HasRoute(peer) && _domSim != null && !_domSim.IsMatchActive)
                    {
                        if (!_replayRequested)
                        {
                            _replayRequested = true;
                            _configLoading = _resources.Load();
                            GD.Print("[SERVER] Replay requested by authenticated client.");
                        }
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
        if (_network.IsJoining(peer)) return;
        (string version, string sessionToken, string rawCallsign) = NetProtocol.ReadHello(br);
        _network.ClearHandshake(peer);

        if (_operations?.ShuttingDown == true)
        {
            peer.Send(0, NetProtocol.WriteJoinRejected("Máy chủ đang tắt vì phòng trống. Hãy nhờ quản trị viên bật lại."), (int)ENetPacketPeer.FlagReliable);
            _network.Flush();
            peer.PeerDisconnectLater(3);
            return;
        }

        string expectedVersion = ProtocolVersion;
        if (version != expectedVersion)
        {
            GD.Print("[SERVER] Rejected incompatible client version.");
            peer.Send(0, NetProtocol.WriteJoinRejected($"Phiên bản client không tương thích (yêu cầu {expectedVersion})"), (int)ENetPacketPeer.FlagReliable);
            _network.Flush();
            peer.PeerDisconnectLater(1);
            return;
        }

        string roomCode = string.Empty;
        if (_elimination != null)
        {
            roomCode = br.ReadString();
            if (_elimination.Phase == RoomPhase.Closed || roomCode != _elimination.Code || sessionToken.Length is < 12 or > 64)
            {
                peer.Send(0, NetProtocol.WriteJoinRejected("Mã phòng không hợp lệ hoặc phòng đã đóng."), (int)ENetPacketPeer.FlagReliable);
                _network.Flush();
                peer.PeerDisconnectLater(2);
                return;
            }
        }

        (string playerAccountToken, string requestedAircraftCode) = NetProtocol.ReadHelloTrailingM11(br);
        bool hasFlagshipExtension = br.BaseStream.Position < br.BaseStream.Length && br.ReadBoolean();
        bool hasLaserExtension = br.BaseStream.Position < br.BaseStream.Length && br.ReadBoolean();
        BattleMapId requestedMap = br.BaseStream.Position < br.BaseStream.Length ? (BattleMapId)br.ReadByte()
            : version == NetProtocol.OrbitalVersion ? BattleMapId.Orbital : BattleMapId.Archipelago;
        string? resumeMatchId = br.BaseStream.Position < br.BaseStream.Length ? br.ReadString() : null;
        if (resumeMatchId?.Length > 64) return;
        BattleMapId serverMap = _survival != null ? BattleMapId.AzureCoast : BattleMapId.Archipelago;
        if (requestedMap != serverMap)
        {
            peer.Send(0, NetProtocol.WriteJoinRejected($"Máy chủ đang dùng {BattleMaps.Name(serverMap)}. Hãy chọn đúng bản đồ trong sảnh."),
                (int)ENetPacketPeer.FlagReliable);
            _network.Flush();
            peer.PeerDisconnectLater(1);
            return;
        }
        bool flagshipRoom = _titanclawEnabled;
        bool wantsFlagship = requestedAircraftCode == TitanclawDefinition.CodeId;
        if (_survival == null && ((flagshipRoom && !hasFlagshipExtension) || (wantsFlagship && !flagshipRoom)))
        {
            string reason = flagshipRoom ? "Hãy cập nhật game để vào phiên hỗ trợ TITANCLAW-X."
                : "Phòng này chưa hỗ trợ TITANCLAW-X. Hãy chọn máy bay khác.";
            peer.Send(0, NetProtocol.WriteJoinRejected(reason), (int)ENetPacketPeer.FlagReliable);
            _network.Flush();
            peer.PeerDisconnectLater(1);
            return;
        }


        if (_network.TryGetSlot(peer, out int existingSlotIdx))
        {
            SendWelcomeToSlot(peer, _slots[existingSlotIdx]);
            return;
        }

        if (_survival != null && !_network.CanQueueSurvivalJoin(!string.IsNullOrEmpty(resumeMatchId)))
        {
            peer.Send(0, NetProtocol.WriteJoinRejected(SurvivalProtocol.JoinBusyMessage), (int)ENetPacketPeer.FlagReliable);
            peer.PeerDisconnectLater(2);
            return;
        }

        string safeCallsign = string.IsNullOrWhiteSpace(rawCallsign) ? "FalconPilot" : rawCallsign.Trim();
        if (_elimination != null && safeCallsign.Any(char.IsControl)) safeCallsign = "FalconPilot";
        if (safeCallsign.Length > 18) safeCallsign = safeCallsign[..18];

        bool allowGuest = BackendEconomyClient.IsBackendDisabledByCli();
        Task<ServerJoinVerification> verification = allowGuest && SessionMode == ServerSessionMode.EndlessAirspace &&
            flagshipRoom && wantsFlagship && string.IsNullOrEmpty(playerAccountToken)
            ? Task.FromResult(new ServerJoinVerification(null, AircraftClassId.Titanclaw, TitanclawDefinition.CodeId, false,
                "Operator-enabled Endless flagship trial", _lockedMatchConfig.VersionNumber))
            : BackendEconomyClient.VerifyServerJoinAsync(playerAccountToken, safeCallsign, requestedAircraftCode,
                roomId: _node.PublicRoomId);
        _network.QueueJoin(peer, new PendingJoin(sessionToken, safeCallsign, playerAccountToken,
            roomCode, hasLaserExtension, resumeMatchId, allowGuest, verification), Time.GetTicksMsec());
    }

    private bool CanAdmit(PendingJoin join) =>
        _operations?.ShuttingDown != true &&
        (_elimination == null || (_elimination.Phase != RoomPhase.Closed && _elimination.Code == join.RoomCode));

    private void AdmitVerifiedPeer(ENetPacketPeer peer, PendingJoin join, ServerJoinVerification verified)
    {
        string sessionToken = join.SessionToken;
        string safeCallsign = join.Callsign;
        string playerAccountToken = join.PlayerAccountToken;
        bool hasLaserExtension = join.SupportsLaser;
        bool allowGuest = join.AllowGuest;
        bool flagshipRoom = _titanclawEnabled;
        if (!verified.JoinAllowed || (!allowGuest && string.IsNullOrEmpty(verified.PlayerId)))
        {
            string reason = verified.JoinAllowed
                ? "Hãy đăng nhập Google trước khi vào trận."
                : verified.Reason;
            peer.Send(0, NetProtocol.WriteJoinRejected(reason), (int)ENetPacketPeer.FlagReliable);
            _network.Flush();
            peer.PeerDisconnectLater(1);
            return;
        }

        if (!string.IsNullOrEmpty(join.ResumeMatchId))
        {
            if (join.ResumeMatchId == ActiveMatchId && verified.PlayerId != null &&
                _slots.FirstOrDefault(slot => slot.HasHuman && slot.SupportsResume &&
                    slot.VerifiedPlayerId == verified.PlayerId && slot.SessionToken == sessionToken &&
                    (slot.ResumeUntil == 0 || slot.ResumeUntil > Time.GetTicksMsec())) is { } previousSlot)
            {
                ResumeVerifiedPeer(peer, previousSlot, playerAccountToken);
            }
            else
            {
                peer.Send(0, NetProtocol.WriteJoinRejected("Phiên vào lại đã hết hạn hoặc trận đã kết thúc."),
                    (int)ENetPacketPeer.FlagReliable);
                peer.PeerDisconnectLater(2);
            }
            return;
        }

        if (_elimination?.IsLocked == true)
        {
            peer.Send(0, NetProtocol.WriteJoinRejected("Phòng riêng đang khóa."),
                (int)ENetPacketPeer.FlagReliable);
            peer.PeerDisconnectLater(2);
            return;
        }

        if (verified.PlayerId != null && _slots.Any(slot => slot.ResumeUntil != 0 &&
            slot.VerifiedPlayerId == verified.PlayerId && slot.SessionToken == sessionToken))
        {
            peer.Send(0, NetProtocol.WriteJoinRejected("Hãy dùng Vào lại trận để lấy lại chỗ đang giữ."),
                (int)ENetPacketPeer.FlagReliable);
            peer.PeerDisconnectLater(2);
            return;
        }

        if (!string.IsNullOrWhiteSpace(verified.VerifiedCallsign)) safeCallsign = verified.VerifiedCallsign;
        if (_survival == null && !flagshipRoom && verified.ApprovedClassId == AircraftClassId.Titanclaw)
            verified = verified with { ApprovedClassId = AircraftClassId.FalconX, ApprovedAircraftCode = "falcon_x", FallbackApplied = true };

        if (_survival == null && SessionMode != ServerSessionMode.CarrierBattle && verified.ApprovedClassId == AircraftClassId.Colossus)
        {
            peer.Send(0, NetProtocol.WriteJoinRejected("Colossus dùng trong chế độ Chiến hạm 4v4."), (int)ENetPacketPeer.FlagReliable);
            peer.PeerDisconnectLater(1);
            return;
        }

        if ((_node.PublicRoomId != null || SessionMode == ServerSessionMode.CarrierBattle || _survival != null) &&
            !string.IsNullOrEmpty(verified.PlayerId) &&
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
                    if (_elimination != null || _survival != null || _slots[i].VerifiedPlayerId != verified.PlayerId)
                    {
                        peer.Send(0, NetProtocol.WriteJoinRejected("Phi công này đang kết nối. Hãy thử lại khi phiên cũ đã ngắt."), (int)ENetPacketPeer.FlagReliable);
                        _network.Flush();
                        peer.PeerDisconnectLater(2);
                        return;
                    }
                    ENetPacketPeer oldPeer = _slots[i].Peer!;
                    HandlePeerDisconnected(oldPeer, "superseded by rejoin SessionToken");
                    oldPeer.PeerDisconnect(0);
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
            _network.Flush();
            peer.PeerDisconnectLater(2);
            return;
        }

        RoomSlot slot = _slots[chosenSlot];
        slot.SupportsResume = join.ResumeMatchId != null;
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
        Transform3D? initialSpawn = null;
        if (_survival != null)
        {
            initialSpawn = _survival.FindSpawn(chosenSlot);
            playerBody.Transform = initialSpawn.Value;
            playerBody.CustomSpawnLocator = _survival.FindSpawn;
            playerBody.AllowManualReset = false;
            playerBody.SuppressWeaponsWhileInvulnerable = true;
        }
        if (_elimination != null)
        {
            playerBody.CustomSpawnLocator = GetEliminationSpawn;
            playerBody.AllowManualReset = false;
        }
        else if (SessionMode == ServerSessionMode.EndlessAirspace)
        {
            playerBody.CustomSpawnLocator = p =>
            {
                Transform3D spawn = EndlessAirspaceSimulation.GetLaunchSpawnTransform(p.SlotIndex);
                if (p.CombatState.AircraftClass == AircraftClassId.Titanclaw)
                    spawn.Origin += Vector3.Up * 135f;
                return spawn;
            };
            playerBody.IsPositionWeaponsSuppressed = _endlessSim!.IsInSafeZone;
        }
        if (SessionMode == ServerSessionMode.CarrierBattle) ConfigureCarrierPilot(playerBody);
        _node.AddChild(playerBody);
        AircraftClassId flightClass = _survival != null ? AircraftClassId.FalconX : verified.ApprovedClassId;
        playerBody.Initialize(_combatSim!, chosenSlot, slot.ActorId, slot.TeamId, safeCallsign, sessionToken, flightClass, initialSpawn);
        AircraftClassSpec joinSpec = _lockedMatchConfig.Get(flightClass);
        playerBody.ApplyAircraftSpec(joinSpec);
        if (_survival != null) playerBody.SetSurvivalLevel(1);
        playerBody.ResetToTeamSpawn(initialSpawn);
        if (_elimination != null)
        {
            playerBody.SetEliminationAircraftActive(false);
        }
        else if (SessionMode == ServerSessionMode.EndlessAirspace)
        {
            playerBody.BeginRunwayDeparture(LaunchAirfields.ForPlayer(chosenSlot));
        }
        else if (SessionMode == ServerSessionMode.CarrierBattle)
        {
            BoardCarrierPilot(playerBody);
        }
        else if (_domSim?.IsMatchActive == true)
        {
            playerBody.BeginRunwayDeparture(LaunchAirfields.ForTeam(slot.TeamId, chosenSlot % 4));
        }

        slot.Peer = peer;
        slot.HumanAircraft = playerBody;
        slot.Callsign = safeCallsign;
        slot.SessionToken = sessionToken;
        slot.PlayerAccountToken = playerAccountToken;
        slot.VerifiedPlayerId = verified.PlayerId;
        slot.ApprovedClass = flightClass;
        slot.SurvivalSkin = _survival != null && SurvivalRules.SupportsSkin(verified.ApprovedClassId)
            ? verified.ApprovedClassId : AircraftClassId.FalconX;
        slot.UsesApexAppearance = flightClass == AircraftClassId.VelyxApex;
        slot.UsesKittyAppearance = flightClass == AircraftClassId.KittyNeon;

        _network.BindPeer(peer, chosenSlot);
        _humanActorIds.Add(slot.ActorId);
        _survival?.AddPilot(playerBody);
        if (_network.PlayerCount > _peakHumans) _peakHumans = _network.PlayerCount;
        if (!string.IsNullOrWhiteSpace(sessionToken))
        {
            _tokenLastSlot[sessionToken] = chosenSlot;
        }

        GD.Print($"[SERVER JOIN] mode={SessionMode} '{safeCallsign}' -> Slot {chosenSlot} (Team={slot.TeamId}, ActorId={slot.ActorId}, Aircraft={verified.ApprovedAircraftCode}, Config=v{_lockedMatchConfig.VersionNumber}, Fallback={verified.FallbackApplied}) | Humans={_network.PlayerCount}/{MaxHumanSlots}, Bots={_activeBots.Count}");

        SendWelcomeToSlot(peer, slot);
        BroadcastRoster();
        BroadcastRoomState();
        if (SessionMode == ServerSessionMode.EndlessAirspace && _endlessSim != null)
        {
            BroadcastReliable(NetProtocol.WriteEndlessState(_endlessSim.BuildNetworkSnapshot(_network.PlayerCount, _activeBots.Count)));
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

        if (SessionMode is ServerSessionMode.EndlessAirspace or ServerSessionMode.OpenSurvival)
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

    private void ResumeVerifiedPeer(ENetPacketPeer peer, RoomSlot slot, string accountToken)
    {
        if (slot.Peer is { } oldPeer)
        {
            _network.Unbind(oldPeer);
            oldPeer.PeerDisconnect(0);
        }
        slot.Peer = peer;
        slot.ResumeUntil = 0;
        slot.PlayerAccountToken = accountToken;
        slot.HumanAircraft!.PlayerAccountToken = accountToken;
        slot.HumanAircraft.ResetInputSequence();
        _network.BindPeer(peer, slot.SlotIndex);
        _survival?.SetConnected(slot.ActorId, true);
        SendWelcomeToSlot(peer, slot);
        BroadcastRoster();
        BroadcastRoomState();
    }

    private void HandlePeerDisconnected(ENetPacketPeer peer, string reason, bool allowResume = false)
    {
        _network.ClearHandshake(peer);
        if (!_network.TryGetSlot(peer, out int slotIdx))
        {
            return;
        }

        _network.Unbind(peer);
        RoomSlot slot = _slots[slotIdx];
        slot.Peer = null;
        _survival?.SetConnected(slot.ActorId, false);
        if (allowResume && slot.SupportsResume && slot.VerifiedPlayerId != null &&
            slot.HumanAircraft != null && ActiveMatchId.Length != 0)
        {
            slot.HumanAircraft.ResetInputSequence();
            slot.ResumeUntil = Time.GetTicksMsec() + ResumeGraceMs;
            return;
        }
        ReleaseDisconnectedSlot(slot, reason);
    }

    private void ReleaseDisconnectedSlot(RoomSlot slot, string reason)
    {
        slot.ResumeUntil = 0;
        slot.SupportsResume = false;
        int slotIdx = slot.SlotIndex;
        string oldCallsign = slot.Callsign;
        if (SessionMode == ServerSessionMode.CarrierBattle && slotIdx % 4 == 0)
        {
            ReleaseCarrierCaptain(slot);
            return;
        }
        _humanActorIds.Remove(slot.ActorId);
        _survival?.RemovePilot(slot.ActorId);
        RecordRoomElimination(slot.ActorId, -1, "do rời phòng");
        if (_survival != null || (_elimination != null && !_elimination.ContainsPilot(slot.ActorId)))
            _tokenLastSlot.Remove(slot.SessionToken);

        if (slot.HumanAircraft != null)
        {
            if ((SessionMode is ServerSessionMode.Domination or ServerSessionMode.CarrierBattle) && _domSim?.IsMatchActive == true)
            {
                CaptureSlotMatchParticipant(slot);
            }
            if (_elimination != null) slot.HumanAircraft.SetEliminationAircraftActive(false);
            if (_survival != null) _combatSim.RemoveProjectilesForActor(slot.ActorId);
            _combatSim?.UnregisterActor(slot.ActorId);
            if (GodotObject.IsInstanceValid(slot.HumanAircraft))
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
        slot.SurvivalSkin = AircraftClassId.FalconX;
        slot.PlayerAccountToken = string.Empty;
        slot.VerifiedPlayerId = null;
        slot.Callsign = string.Empty;
        slot.SessionToken = string.Empty;

        if (SessionMode != ServerSessionMode.CarrierBattle) RefreshBotFill();
        BroadcastRoster();
        BroadcastRoomState();
        if (SessionMode == ServerSessionMode.EndlessAirspace && _endlessSim != null && _network.PlayerCount > 0)
        {
            BroadcastReliable(NetProtocol.WriteEndlessState(_endlessSim.BuildNetworkSnapshot(_network.PlayerCount, _activeBots.Count)));
        }

        GD.Print($"[SERVER LEAVE] mode={SessionMode} '{oldCallsign}' freed Slot {slotIdx} ({reason}) | Humans={_network.PlayerCount}/{MaxHumanSlots}, Bots={_activeBots.Count}");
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
            BuildWorldSnapshot(_survival != null ? slot : null), survival: _survival != null);
        if (slot.SupportsResume && !string.IsNullOrEmpty(slot.VerifiedPlayerId))
            peer.Send(0, NetProtocol.WriteResumeMatch(ActiveMatchId), (int)ENetPacketPeer.FlagReliable);

        peer.Send(0, welcome, (int)ENetPacketPeer.FlagReliable);
        TrackOutbound(welcome.Length);

        byte[] cfgSync = WriteMatchConfigForSlots();
        peer.Send(0, cfgSync, (int)ENetPacketPeer.FlagReliable);
        TrackOutbound(cfgSync.Length);
        _survival?.UpdateShipSnapshots(_dockedEscortMasks);
        SendSurvivalWorld(peer, slot, reliable: true);
        SendCurrentHotspot(peer);

        if (SessionMode == ServerSessionMode.EndlessAirspace && _endlessSim != null)
        {
            byte[] endlessState = NetProtocol.WriteEndlessState(_endlessSim.BuildNetworkSnapshot(_network.PlayerCount, _activeBots.Count));
            peer.Send(0, endlessState, (int)ENetPacketPeer.FlagReliable);
            TrackOutbound(endlessState.Length);
        }

        _network.Flush();
    }

    private void BroadcastRoster()
    {
        if (_survival != null)
        {
            _survivalRosterDirty = true;
            return;
        }
        BroadcastReliable(NetProtocol.WriteRoster(BuildRosterArray()));
        BroadcastReliable(WriteMatchConfigForSlots());

        foreach (RoomSlot slot in _slots)
        {
            if (slot.HumanAircraft?.CombatState.Titanclaw != null) continue;
            BroadcastReliable(NetProtocol.WriteAircraftAppearance(false, slot.SlotIndex, slot.HasHuman && slot.UsesApexAppearance));
            if (slot.HasHuman && slot.UsesKittyAppearance)
                BroadcastReliable(NetProtocol.WriteExclusiveAppearance(false, slot.SlotIndex, (byte)AircraftClassId.KittyNeon));
        }
    }

    private byte[] WriteMatchConfigForSlots()
    {
        if (_survival != null)
            return _survivalJoinConfig ??= ReferenceEquals(_lockedMatchConfig, AircraftCatalog.DefaultSnapshot)
                ? NetProtocol.WriteDefaultMatchSlots(Array.Empty<(byte, byte)>())
                : NetProtocol.WriteMatchConfigSync(_lockedMatchConfig, Array.Empty<(byte, byte)>());

        var slotClasses = BuildSlotClassPairs();
        return NetProtocol.WriteMatchConfigSync(_lockedMatchConfig, slotClasses);
    }

    private (int ActorId, string Callsign)[] ConnectedPilots() => _slots.Where(slot => slot.HasHuman)
        .Select(slot => (slot.ActorId, slot.Callsign)).ToArray();

    private void BroadcastRoomState()
    {
        if (_elimination != null && _network.PlayerCount > 0)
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

    private object? RunRoomCommand(RoomControl.Command command)
    {
        var (action, code, capacity, _) = command;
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
            if (_network.PlayerCount < 2)
            {
                _configCommand = null;
                _configLoading = null;
                return new { ok = false, message = "Cần ít nhất 2 phi công để bắt đầu." };
            }
            if (!ReferenceEquals(_configCommand, command))
            {
                _configCommand = command;
                _configLoading = _resources.Load();
            }
            if (!TryLockMatchConfig()) return null;
            _configCommand = null;
            room.Start(ConnectedPilots());
            _combatSim!.ClearProjectiles();
            foreach (RoomSlot slot in _slots)
            {
                if (slot.HumanAircraft != null)
                {
                    slot.HumanAircraft.ApplyAircraftSpec(_lockedMatchConfig.Get(slot.ApprovedClass));
                    slot.HumanAircraft.SetEliminationAircraftActive(true);
                    slot.HumanAircraft.BeginRunwayDeparture(LaunchAirfields.ForPlayer(slot.SlotIndex));
                }
            }
            BroadcastReliable(NetProtocol.WriteMatchConfigSync(_lockedMatchConfig, BuildSlotClassPairs()));
            BroadcastRoomState();
        }
        else if (action == "close")
        {
            BroadcastReliable(NetProtocol.WriteSimple(NetMsgType.S2C_RoomClosed));
            room.Close();
            foreach (ENetPacketPeer peer in _network.Peers.ToArray())
            {
                HandlePeerDisconnected(peer, "room closed");
                peer.PeerDisconnectLater(0);
            }
            _tokenLastSlot.Clear();
            foreach (RoomSlot slot in _slots)
                if (slot.ResumeUntil != 0) ReleaseDisconnectedSlot(slot, "room closed");
            _combatSim!.ClearProjectiles();
            return new { ok = true, code, port = Port, phase = "closed", isLocked = false };
        }
        else if (action is "lock" or "unlock") room.IsLocked = action == "lock";
        else if (action != "status") return new { ok = false, message = "Lệnh quản trị không hợp lệ." };

        RoomState state = room.GetState(ConnectedPilots());
        return new
        {
            ok = true, code = room.Code, port = Port, phase = state.Phase.ToString().ToLowerInvariant(),
            players = _network.PlayerCount, capacity = state.Capacity, secondsLeft = Mathf.CeilToInt(state.SecondsLeft),
            winnerActorId = state.WinnerActorId, standings = state.Standings, isLocked = room.IsLocked
        };
    }

    private Transform3D GetEliminationSpawn(ServerPlayerAircraft pilot) =>
        LaunchAirfields.ForPlayer(pilot.SlotIndex).Sample(out _);

    private void BroadcastReliable(byte[] payload)
    {
        if (!_network.IsBound || _network.PlayerCount == 0) return;

        _network.Broadcast(0, payload, ENetPacketPeer.FlagReliable, admittedOnly: _elimination != null || _survival != null);
        TrackOutbound((long)payload.Length * _network.PlayerCount);
    }

    private void BroadcastUnreliable(byte[] payload)
    {
        if (!_network.IsBound || _network.PlayerCount == 0) return;

        _network.Broadcast(1, payload, ENetPacketPeer.FlagUnsequenced, admittedOnly: false);
        TrackOutbound((long)payload.Length * _network.PlayerCount);
    }

    private void SendCombatEvent(byte[] payload, Vector3 position, int sourceId = -1, int targetId = -1, bool cosmetic = false)
    {
        if (_survival == null)
        {
            BroadcastReliable(payload);
            return;
        }
        foreach (var (peer, slotIndex) in _network.Routes)
        {
            RoomSlot slot = _slots[slotIndex];
            if (slot.HumanAircraft is not { } pilot) continue;
            bool participant = pilot.ActorId == sourceId || pilot.ActorId == targetId;
            if (!participant && !AllowSurvivalCombatVisual(slot, pilot, position)) continue;
            bool reliable = participant && !cosmetic;
            peer.Send(reliable ? 0 : 1, payload,
                (int)(reliable ? ENetPacketPeer.FlagReliable : ENetPacketPeer.FlagUnsequenced));
            TrackOutbound(payload.Length);
        }
    }

    private void BroadcastWorldSnapshots()
    {
        if (!_network.IsBound || _network.PlayerCount == 0) return;

        WorldSnapshotPacket fullSnap = BuildWorldSnapshot();
        if (_survival != null)
        {
            BroadcastSurvivalSnapshots(fullSnap);
            return;
        }
        if (!EnableDistantEntityThrottle || SessionMode != ServerSessionMode.EndlessAirspace)
        {
            byte[] bytes = NetProtocol.WriteSnapshot(fullSnap);
            _network.Broadcast(1, bytes, SnapshotFlags(bytes.Length), admittedOnly: _elimination != null);
            TrackOutbound((long)bytes.Length * _network.PlayerCount, snapshotPackets: _network.PlayerCount);
            return;
        }

        // Distant-Entity Throttling: local + near actors (<= DistantEntityRangeMeters) at 30 Hz, far actors at 10 Hz (every 3rd snapshot)
        bool includeDistantThisSnap = (_snapshotSeq % 3) == 0;
        float range = DistantEntityRangeMeters;
        float rangeSq = range * range;
        Vector3 extent = Vector3.One * range;
        if (!includeDistantThisSnap)
        {
            _replicatedActors.Reset();
            _replicatedActorIndices.Clear();
            _inactiveActorIndices.Clear();
            foreach (var actor in fullSnap.Actors)
            {
                int index = _replicatedActors.Count;
                _replicatedActors.Add(actor, actor.Position);
                _replicatedActorIndices.Add(actor.ActorId, index);
                if (!actor.IsAlive) _inactiveActorIndices.Add(index);
            }
        }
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

        foreach (var kv in _network.Routes)
        {
            ENetPacketPeer peer = kv.Key;
            RoomSlot ownerSlot = _slots[kv.Value];
            Vector3 refPos = ownerSlot.HumanAircraft?.GlobalPosition ?? Vector3.Zero;
            Vector3 min = refPos - extent, max = refPos + extent;

            peerSnap.Actors.Clear();
            if (includeDistantThisSnap) peerSnap.Actors.AddRange(fullSnap.Actors);
            else
            {
                _replicatedActors.Collect(min, max, _replicationCandidates);
                foreach (int index in _inactiveActorIndices) IncludeReplicationIndex(index);
                if (_replicatedActorIndices.TryGetValue(ownerSlot.ActorId, out int ownerIndex)) IncludeReplicationIndex(ownerIndex);
                foreach (int index in _replicationCandidates)
                {
                    var actor = _replicatedActors[index];
                    if (actor.ActorId == ownerSlot.ActorId || !actor.IsAlive ||
                        actor.Position.DistanceSquaredTo(refPos) <= rangeSq) peerSnap.Actors.Add(actor);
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
            peer.Send(1, bytes, (int)SnapshotFlags(bytes.Length));
            TrackOutbound(bytes.Length, snapshotPackets: 1);
        }
        _network.Flush();
    }

    private void IncludeReplicationIndex(int index)
    {
        int position = _replicationCandidates.BinarySearch(index);
        if (position < 0) _replicationCandidates.Insert(~position, index);
    }

    private static ulong SnapshotFlags(int bytes) =>
        (ulong)(bytes > 1100 ? ENetPacketPeer.FlagUnreliableFragment : ENetPacketPeer.FlagUnsequenced);

    private void TrackOutbound(long totalBytesSentAcrossPeers, long snapshotPackets = 0)
    {
        _windowOutboundBytes += totalBytesSentAcrossPeers;
        _windowSnapshotPackets += snapshotPackets;
        _totalOutboundBytes += totalBytesSentAcrossPeers;
        _totalSnapshotPackets += snapshotPackets;
    }

    private void RecordTickMetrics(double tickMs, float dt)
    {
        float logInterval = MetricsLogIntervalSeconds;
        if (logInterval > 0f) _tickMsSamples.Add(tickMs);
        if (_totalTickMsSamples.Count < 8192)
        {
            _totalTickMsSamples.Add(tickMs);
        }

        _metricsWindowSeconds += dt;
        _windowPeerSecondsSamples += _network.PlayerCount;
        if (_network.PlayerCount > 0)
        {
            _totalActiveSeconds += dt;
            _totalPeerTicks += _network.PlayerCount;
        }

        if (logInterval > 0f && _metricsWindowSeconds >= logInterval)
        {
            EmitMetricsSummary("WINDOW");
            _tickMsSamples.Clear();
            _metricsWindowSeconds = 0.0;
            _windowOutboundBytes = 0;
            _windowSnapshotPackets = 0;
            _windowPeerSecondsSamples = 0;
        }
    }

    internal void EmitMetricsSummary(string label)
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
            $"humans={_network.PlayerCount} (avg={avgHumans:F1}, peak={_peakHumans}) bots={_activeBots.Count + (_survival?.ActiveBotCount ?? 0)} | " +
            $"tick_avg={avgMs:F3}ms tick_p95={p95Ms:F3}ms tick_max={maxMs:F3}ms | " +
            $"out_per_client={perClientKbps:F2}KB/s total_out={totalKbps:F2}KB/s avg_pkt={avgSnapBytes:F0}B | " +
            $"static_mem={staticMemMb:F1}MB");
    }

    private SlotRosterEntry[] BuildRosterArray()
    {
        if (SessionMode == ServerSessionMode.EndlessAirspace)
        {
            List<SlotRosterEntry> active = new(_network.PlayerCount + _activeBots.Count);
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
                s.Callsign,
                _survival != null && s.IsDedicatedBotSlot
                    ? _survival.Escort((i - MaxHumanSlots) / SurvivalTuning.MaxEscortsPerConvoy).Model
                    : SurvivalEscortModel.DeckFighter);
        }
        return arr;
    }

    private WorldSnapshotPacket BuildWorldSnapshot(RoomSlot? welcomeSlot = null)
    {
        WorldSnapshotPacket snap = new()
        {
            ServerTick = _serverTick,
            RemainingSeconds = SessionMode == ServerSessionMode.EndlessAirspace
                ? (_endlessSim?.SessionElapsedSeconds ?? 0.0f)
                : (_domSim?.RemainingSeconds ?? 0.0f),
            BlueScore = _domSim?.BlueScore ?? 0,
            RedScore = _domSim?.RedScore ?? 0,
            Outcome = SessionMode is ServerSessionMode.EndlessAirspace or ServerSessionMode.OpenSurvival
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

        int lastSlot = welcomeSlot?.SlotIndex ?? (_slots.Length - 1);
        for (int i = welcomeSlot?.SlotIndex ?? 0; i <= lastSlot; i++)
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
                    SurvivalLevel = p.SurvivalLevel,
                    SurvivalSkin = s.SurvivalSkin,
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

        if (_combatSim != null && welcomeSlot == null)
        {
            foreach (MissileInstance m in _combatSim.ActiveMissiles)
            {
                if (m.Active)
                {
                    if (_survival == null && snap.Missiles.Count == byte.MaxValue) break;
                    snap.Missiles.Add(new MissileNetState(m.Id, m.Position, m.Direction, m.VisualAircraftClass, m.Age,
                        m.VisualLaunchUp, m.TargetActorId));
                }
            }
        }

        snap.RocketCatalogVersion = _rocketCatalogVersion;
        return snap;
    }
}
