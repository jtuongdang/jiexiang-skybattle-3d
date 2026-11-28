using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using SkyBattle3D.Combat;
using SkyBattle3D.Endless;
using SkyBattle3D.Flight;
using SkyBattle3D.Modes;
using SkyBattle3D.Network;
using SkyBattle3D.UI;

namespace SkyBattle3D.Diagnostics;

/// <summary>
/// Milestone 10 Endless Airspace verification & load-testing runner:
/// 1. `--endless-test-role pilot_a | pilot_b`:
///    Real 2-client E2E functional test (join mid-session, zone transitions, single-claim supply drop & reward,
///    water crash + respawn, repeated leave/rejoin with exact slot reclaim and 0 duplicate proxies, Hangar return).
/// 2. `--endless-load-clients <N> --host <ip> --port <p> --duration <sec>`:
///    Spawns N independent real ENet UDP clients (each with its own ENetConnection socket, SessionToken,
///    60 Hz C2S_Input steering across all 3 sectors, and snapshot consumption) to load-test 2, 10, and 20 clients.
/// 3. `--endless-bench-client --host <ip> --port <p> --duration <sec>`:
///    Runs 1 real full client (FlightTestScene + HUD + visuals/interpolation) to measure authentic client frame time.
/// </summary>
public partial class EndlessTestAndLoadRunner : Node
{
    private sealed class LoadSwarmClient
    {
        public int Index;
        public string Callsign = string.Empty;
        public string Token = string.Empty;
        public ENetConnection? Enet;
        public ENetPacketPeer? Peer;
        public bool Welcomed;
        public int AssignedSlot = -1;
        public int AssignedActorId = -1;
        public uint InputSeq;
        public uint ClientTick;
        public long InboundBytes;
        public long InboundSnapshots;
        public int LatestActorsInSnap;
        public Vector3 LatestPos;
        public Vector3 OrbitTarget;
    }

    private string _role = string.Empty;
    private string _host = NetProtocol.DefaultHost;
    private int _port = NetProtocol.DefaultEndlessPort;
    private string _token = "endless_tok";
    private int _loadClientCount;
    private bool _benchClientMode;
    private float _durationSec = 15.0f;

    private OnlineClientController? _client;
    private PlayerAircraft? _player;
    private EndlessAirspaceSimulation? _endlessSim;
    private TrainingDirector? _director;

    // E2E 2-client state
    private float _elapsed;
    private float _rivalEvadeTimer;
    private Vector3 _rivalEvadeTarget;
    private float _rivalBurstTimer;
    private float _rivalBurstCd = 0.8f;
    private float _rivalMissileCd = 5.0f;
    private bool _rivalSawOpponent;
    private bool _sawLaunchZone;
    private bool _sawCombatZone;
    private bool _sawSupplyZone;
    private bool _sawActiveSupply;
    private bool _sawSupplyClaimedEvent;
    private uint _claimedEventId;
    private bool _sawCrashDeath;
    private bool _sawRespawnAfterCrash;
    private int _rejoinCyclesDone;
    private int _initialSlot = -1;
    private bool _inRejoinPause;
    private float _rejoinTimer;
    private bool _sawRemotePeer;
    private bool _failed;
    private int _stage; // pilot_a state machine

    // Load swarm state
    private readonly List<LoadSwarmClient> _swarm = new();
    private double _swarmElapsed;

    // Bench client frame-time state
    private readonly List<double> _frameMsSamples = new(2048);
    private double _benchElapsed;
    private double _benchWallElapsed;
    private bool _benchConnectIssued;
    private bool _benchJoined;

    public override void _Ready()
    {
        string[] args = OS.GetCmdlineUserArgs().Concat(OS.GetCmdlineArgs()).ToArray();
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--endless-test-role" && i + 1 < args.Length) _role = args[++i];
            else if (args[i] == "--host" && i + 1 < args.Length) _host = args[++i];
            else if (args[i] == "--port" && i + 1 < args.Length && int.TryParse(args[i + 1], out int p)) { _port = p; i++; }
            else if (args[i] == "--token" && i + 1 < args.Length) _token = args[++i];
            else if (args[i] == "--endless-load-clients" && i + 1 < args.Length && int.TryParse(args[i + 1], out int lc)) { _loadClientCount = lc; i++; }
            else if (args[i] == "--endless-bench-client") _benchClientMode = true;
            else if (args[i] == "--duration" && i + 1 < args.Length && float.TryParse(args[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out float d)) { _durationSec = d; i++; }
        }

        if (string.IsNullOrEmpty(_role) && _loadClientCount <= 0 && !_benchClientMode)
        {
            SetProcess(false);
            SetPhysicsProcess(false);
            return;
        }

        _client = GetNode<OnlineClientController>("../OnlineClientController");
        _player = GetNode<PlayerAircraft>("../FalconX");
        _endlessSim = GetNode<EndlessAirspaceSimulation>("../EndlessAirspaceSimulation");
        _director = GetNode<TrainingDirector>("../TrainingDirector");

        if (_loadClientCount > 0)
        {
            StartLoadSwarm();
            return;
        }

        if (_benchClientMode)
        {
            StartBenchClient();
            return;
        }

        _client.SessionToken = _token;
        _client.TestAgentOverrideActive = true;
        _client.EndlessEventReceived += OnEndlessEvent;

        if (_role == "pilot_a")
        {
            GD.Print($"[ENDLESS TEST 'pilot_a'] Connecting to {_host}:{_port}...");
            _client.ConnectToRoom(_host, _port, "EndlessAlpha");
        }
        else if (_role == "pilot_b")
        {
            GD.Print($"[ENDLESS TEST 'pilot_b'] Waiting 1.4s for mid-session join to {_host}:{_port}...");
        }
        else if (_role == "solo_rival")
        {
            GD.Print($"[ANTIGRAVITY SOLO] Connecting to {_host}:{_port} as 'Antigravity' for 1v1 solo...");
            _client.ConnectToRoom(_host, _port, "Antigravity");
        }
    }

    public override void _ExitTree()
    {
        foreach (LoadSwarmClient c in _swarm)
        {
            if (c.Peer != null && c.Welcomed)
            {
                c.Peer.Send(0, NetProtocol.WriteSimple(NetMsgType.C2S_LeaveRoom), (int)ENetPacketPeer.FlagReliable);
                c.Enet?.Flush();
                c.Peer.PeerDisconnectNow(0);
            }
            c.Enet?.Destroy();
        }
        _swarm.Clear();
    }

    private void OnEndlessEvent(EndlessNetEventKind kind, uint eventId, int actorId, string callsign, Vector3 _pos)
    {
        if (kind == EndlessNetEventKind.SupplyClaimed)
        {
            _sawSupplyClaimedEvent = true;
            _claimedEventId = eventId;
            GD.Print($"[ENDLESS TEST '{_role}'] Received SupplyClaimed event: Crate #{eventId} winner='{callsign}' (ActorId={actorId})");
        }
    }

    public override void _Process(double delta)
    {
        if (_benchClientMode && _benchJoined)
        {
            _frameMsSamples.Add(delta * 1000.0);
        }
    }

    public override void _PhysicsProcess(double delta)
    {
        float dt = (float)delta;
        if (_loadClientCount > 0)
        {
            StepLoadSwarm(dt);
            return;
        }
        if (_benchClientMode)
        {
            StepBenchClient(dt);
            return;
        }

        _elapsed += dt;
        if (_role == "solo_rival")
        {
            StepSoloRival(dt);
            return;
        }
        if (_elapsed > 45.0f)
        {
            GD.PrintErr($"[ENDLESS TEST '{_role}'] TIMEOUT after 45s (stage={_stage}).");
            GetTree().Quit(1);
            return;
        }

        if (_role == "pilot_a") StepPilotA(dt);
        else if (_role == "pilot_b") StepPilotB(dt);
    }

    // =========================================================================
    // 1. REAL 2-CLIENT END-TO-END FUNCTIONAL VERIFICATION
    // =========================================================================

    private void StepPilotA(float dt)
    {
        if (_client == null || _player == null || _endlessSim == null) return;

        // Rejoin pause window (stage 4)
        if (_inRejoinPause)
        {
            _rejoinTimer -= dt;
            if (_rejoinTimer <= 0.0f)
            {
                _inRejoinPause = false;
                GD.Print($"[ENDLESS TEST 'pilot_a'] Rejoin cycle #{_rejoinCyclesDone + 1} with same SessionToken '{_token}'...");
                _client.ConnectToRoom(_host, _port, "EndlessAlpha");
            }
            return;
        }

        if (_client.State != OnlineConnectionState.InMatch || !_endlessSim.IsSessionActive)
        {
            return;
        }

        if (_initialSlot < 0)
        {
            _initialSlot = _client.AssignedSlot;
            Assert(_client.ActiveSessionMode == ServerSessionMode.EndlessAirspace, "Server session mode is not EndlessAirspace.");
            Assert(_director!.SessionMode == GameSessionMode.OnlineEndlessActive, $"Expected OnlineEndlessActive, got {_director.SessionMode}");
            Assert(_player.SelectedClassId == AircraftClassId.FalconX, "Multiplayer aircraft must match server-confirmed Falcon X.");
            GD.Print($"[ENDLESS TEST 'pilot_a'] Joined Slot {_initialSlot} (ActorId={_client.AssignedActorId}), SupplyCrate=#{_endlessSim.SupplyDrop.EventId} Status={_endlessSim.SupplyDrop.Status}");
        }

        VerifyNoDuplicateRosterSlots();

        EndlessZoneKind z = EndlessAirspaceSimulation.ClassifyZone(_player.GlobalPosition);
        if (z == EndlessZoneKind.LaunchSafe) _sawLaunchZone = true;
        if (z == EndlessZoneKind.CombatZone) _sawCombatZone = true;
        if (z == EndlessZoneKind.SupplyZone) _sawSupplyZone = true;
        if (_endlessSim.SupplyDrop.EventId > 0 && _endlessSim.SupplyDrop.Status == SupplyDropStatus.Active)
        {
            _sawActiveSupply = true;
        }

        switch (_stage)
        {
            case 0: // Fly North through Combat Zone -> Supply Zone -> claim Supply Drop Crate #1!
                if (!_sawCombatZone)
                {
                    SteerToward(new Vector3(0.0f, 175.0f, -1180.0f), throttle: 1.0f, boost: true);
                }
                else if (_endlessSim.SupplyDrop.Status == SupplyDropStatus.Active)
                {
                    SteerToward(_endlessSim.SupplyDrop.Position, throttle: 1.0f, boost: true);
                }

                if (_endlessSim.SupplyDrop.Status == SupplyDropStatus.Claimed &&
                    _endlessSim.SupplyDrop.WinnerActorId == _client.AssignedActorId)
                {
                    Assert(_endlessSim.SupplyDrop.TotalClaims >= 1, "TotalClaims did not increment on claim.");
                    Assert(_player.CombatState.Health >= _player.CombatState.MaxHealth * 0.99f &&
                           _player.CombatState.Shield >= _player.CombatState.MaxShield * 0.99f &&
                           _player.State.BoostEnergy >= 90.0f,
                        "Supply Drop reward did not restore HP/Shield/Boost!");
                    GD.Print($"[ENDLESS TEST 'pilot_a'] Claimed Crate #{_endlessSim.SupplyDrop.EventId} with full reward verified! Transitioning to water-crash test...");
                    _stage = 1;
                }
                break;

            case 1: // Dive into ocean to verify M07 collision rule (1 death + explosion + respawn in Endless!)
                if (!_sawCrashDeath)
                {
                    SteerToward(_player.GlobalPosition + new Vector3(0.0f, -240.0f, -120.0f), throttle: 1.0f, boost: true);
                    if (!_player.CombatState.IsAlive && _player.CombatState.Deaths >= 1)
                    {
                        _sawCrashDeath = true;
                        GD.Print($"[ENDLESS TEST 'pilot_a'] Verified lethal water crash in Endless (Deaths={_player.CombatState.Deaths}). Waiting for respawn...");
                    }
                }
                else
                {
                    if (_player.CombatState.IsAlive)
                    {
                        _sawRespawnAfterCrash = true;
                        GD.Print($"[ENDLESS TEST 'pilot_a'] Verified respawn after crash at {_player.GlobalPosition} (Zone={EndlessAirspaceSimulation.ClassifyZone(_player.GlobalPosition)}). Starting 2x leave/rejoin test...");
                        _stage = 2;
                    }
                }
                break;

            case 2: // Repeated leave & rejoin test (2 cycles)
                if (_rejoinCyclesDone < 2)
                {
                    if (_client.AssignedSlot == _initialSlot)
                    {
                        if (_rejoinCyclesDone > 0)
                        {
                            GD.Print($"[ENDLESS TEST 'pilot_a'] Rejoin #{_rejoinCyclesDone} reclaimed exact Slot {_client.AssignedSlot} with 0 duplicates!");
                        }
                        _rejoinCyclesDone++;
                        _client.DisconnectFromServer(notifyServer: true, reason: string.Empty);
                        _inRejoinPause = true;
                        _rejoinTimer = 0.7f;
                    }
                    else
                    {
                        Assert(false, $"Rejoin changed slot from {_initialSlot} to {_client.AssignedSlot}!");
                    }
                }
                else
                {
                    Assert(_client.AssignedSlot == _initialSlot, $"Final rejoin slot mismatch: expected {_initialSlot}, got {_client.AssignedSlot}.");
                    Assert(_sawLaunchZone && _sawCombatZone && _sawSupplyZone,
                        $"Did not traverse all 3 Endless sectors (launch={_sawLaunchZone}, combat={_sawCombatZone}, supply={_sawSupplyZone}).");
                    Assert(_sawActiveSupply && _sawSupplyClaimedEvent, "Missing Supply Drop active/claim observation.");
                    Assert(_sawCrashDeath && _sawRespawnAfterCrash, "Missing crash/respawn verification.");
                    _stage = 3;
                    _ = FinishPilotAToHangarAsync();
                }
                break;
        }
    }

    private async Task FinishPilotAToHangarAsync()
    {
        SceneTree tree = GetTree();
        LaunchContext.SuppressCliRoutingOnce = true;
        _director!.ReturnToHangar();
        for (int i = 0; i < 60; i++)
        {
            await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            if (tree.CurrentScene?.Name == "HangarScene")
            {
                GD.Print($"[ENDLESS TEST 'pilot_a'] PASS: Joined Endless, traversed XP->GT->TT, claimed Crate #{_claimedEventId}, verified crash+respawn, 2x leave/rejoin on Slot {_initialSlot}, and returned cleanly to Hangar!");
                tree.Quit(_failed ? 1 : 0);
                return;
            }
        }
        GD.PrintErr("[ENDLESS TEST 'pilot_a'] FAIL: Did not return to HangarScene.");
        tree.Quit(1);
    }

    private void StepPilotB(float dt)
    {
        if (_client == null || _endlessSim == null || _player == null) return;

        if (_client.State == OnlineConnectionState.Disconnected && _elapsed >= 1.4f && !_sawActiveSupply)
        {
            GD.Print($"[ENDLESS TEST 'pilot_b'] Mid-joining running Endless session at {_host}:{_port}...");
            _client.ConnectToRoom(_host, _port, "EndlessBravo");
            return;
        }

        if (_client.State != OnlineConnectionState.InMatch || !_endlessSim.IsSessionActive)
        {
            return;
        }

        VerifyNoDuplicateRosterSlots();

        if (_endlessSim.SupplyDrop.EventId > 0)
        {
            _sawActiveSupply = true;
        }
        if (_client.LatestRoster.Any(r => r.Occupied && !r.IsBot && r.Callsign == "EndlessAlpha"))
        {
            _sawRemotePeer = true;
        }

        // Orbit safely near Combat/Supply boundary so we observe pilot_a claim & disconnect/rejoin while session stays alive!
        SteerToward(new Vector3(260.0f, 210.0f, -1550.0f), throttle: 0.60f, boost: false);

        if (_sawSupplyClaimedEvent)
        {
            // Wait until pilot_a has departed at least once after claiming & session stays running cleanly
            if (_elapsed > 22.0f || (_sawRemotePeer && _endlessSim.ConnectedHumansCount == 1 && _elapsed > 14.0f))
            {
                Assert(_sawActiveSupply, "Mid-joiner 'pilot_b' did not see live Supply Drop state.");
                Assert(_sawRemotePeer, "Mid-joiner 'pilot_b' did not see remote peer EndlessAlpha.");
                Assert(_endlessSim.SupplyDrop.TotalClaims == 1, $"Expected exactly 1 claim on Crate #{_claimedEventId}, got {_endlessSim.SupplyDrop.TotalClaims}.");
                GD.Print($"[ENDLESS TEST 'pilot_b'] PASS: Mid-joined active session, saw Crate #{_claimedEventId} & peer movement, session persisted cleanly through peer leave/rejoin!");
                _client.DisconnectFromServer(notifyServer: true, reason: string.Empty);
                GetTree().Quit(_failed ? 1 : 0);
            }
        }
    }

    private void VerifyNoDuplicateRosterSlots()
    {
        if (_client == null) return;
        HashSet<int> slots = new();
        HashSet<int> actors = new();
        foreach (SlotRosterEntry e in _client.LatestRoster)
        {
            if (!e.Occupied) continue;
            Assert(slots.Add(e.SlotIndex), $"Duplicate SlotIndex {e.SlotIndex} in roster!");
            Assert(actors.Add(e.ActorId), $"Duplicate ActorId {e.ActorId} in roster!");
        }
    }

    private void SteerToward(Vector3 target, float throttle, bool boost)
    {
        if (_player == null || _client == null) return;
        Vector3 toTarget = (target - _player.GlobalPosition).Normalized();
        Basis b = _player.GlobalBasis.Orthonormalized();
        float pitch = Mathf.Clamp(toTarget.Dot(b.Y.Normalized()) * 2.3f, -1.0f, 1.0f);
        float yaw = Mathf.Clamp(toTarget.Dot(b.X.Normalized()) * 2.1f, -1.0f, 1.0f);
        float roll = Mathf.Clamp(-b.X.Y * 1.4f, -0.6f, 0.6f);
        float thrAxis = Mathf.Clamp((throttle - _player.State.Throttle) * 3.0f, -1.0f, 1.0f);

        _client.TestAgentFlightInput = new FlightInputSample(thrAxis, pitch, yaw, roll, boost);
        _client.TestAgentButtons = boost ? InputButtons.Boost : InputButtons.None;
    }

    private void StepSoloRival(float dt)
    {
        if (_client == null || _player == null || _endlessSim == null) return;

        if (_client.State == OnlineConnectionState.Disconnected)
        {
            _rejoinTimer += dt;
            if (_rejoinTimer >= 2.0f)
            {
                _rejoinTimer = 0.0f;
                _client.ConnectToRoom(_host, _port, "Antigravity");
            }
            return;
        }
        if (_client.State != OnlineConnectionState.InMatch || !_player.CombatState.IsAlive) return;

        _rivalBurstCd = Mathf.Max(0.0f, _rivalBurstCd - dt);
        _rivalMissileCd = Mathf.Max(0.0f, _rivalMissileCd - dt);

        RemoteAircraftProxy? opponent = null;
        float bestDist = float.MaxValue;
        foreach (RemoteAircraftProxy proxy in _client.RemoteSlots.Values)
        {
            if (proxy.TeamId == _client.AssignedTeamId || !proxy.CombatState.IsAlive) continue;
            float d = _player.GlobalPosition.DistanceTo(proxy.GlobalPosition);
            if (d < bestDist)
            {
                bestDist = d;
                opponent = proxy;
            }
        }

        if (opponent != null && !_rivalSawOpponent)
        {
            _rivalSawOpponent = true;
            GD.Print($"[ANTIGRAVITY SOLO] Opponent '{opponent.DisplayName}' entered! Waiting in Combat Zone for 1v1!");
        }
        else if (opponent == null && _rivalSawOpponent)
        {
            _rivalSawOpponent = false;
        }

        Vector3 target = new(Mathf.Cos(_elapsed * 0.45f) * 280.0f, 185.0f, -1180.0f + Mathf.Sin(_elapsed * 0.45f) * 280.0f);
        float desiredThrottle = 0.62f;
        InputButtons buttons = InputButtons.None;

        bool oppInSafe = opponent != null && EndlessAirspaceSimulation.IsInSafeLaunchZone(opponent.GlobalPosition);
        Basis b = _player.GlobalBasis.Orthonormalized();
        Vector3 fwd = (-b.Z).Normalized();
        Vector3 right = b.X.Normalized();
        Vector3 up = b.Y.Normalized();

        if (_rivalEvadeTimer > 0.0f)
        {
            _rivalEvadeTimer -= dt;
            target = _rivalEvadeTarget;
            desiredThrottle = 0.85f;
            if (_player.State.BoostEnergy > 45.0f) buttons |= InputButtons.Boost;
        }
        else if (opponent != null && !oppInSafe)
        {
            float dist = _player.GlobalPosition.DistanceTo(opponent.GlobalPosition);
            SupplyDropState drop = _endlessSim.SupplyDrop;
            if (drop.EventId > 0 && drop.Status == SupplyDropStatus.Active &&
                (_player.GlobalPosition.DistanceTo(drop.Position) < 520.0f || _player.CombatState.Health < 450.0f))
            {
                target = drop.Position;
                desiredThrottle = 0.95f;
                if (_player.State.BoostEnergy > 35.0f) buttons |= InputButtons.Boost;
            }
            else if (dist < 165.0f)
            {
                _rivalEvadeTimer = 2.4f;
                float side = ((int)_elapsed % 2 == 0) ? 1.0f : -1.0f;
                _rivalEvadeTarget = _player.GlobalPosition + right * (side * 280.0f) + Vector3.Up * 55.0f + fwd * 220.0f;
                _rivalEvadeTarget.Y = Mathf.Clamp(_rivalEvadeTarget.Y, 120.0f, 290.0f);
                target = _rivalEvadeTarget;
                desiredThrottle = 0.85f;
            }
            else
            {
                float leadT = Mathf.Clamp(dist / 760.0f, 0.05f, 0.9f);
                target = opponent.GlobalPosition + opponent.CombatVelocity * leadT;
                target.Y = Mathf.Clamp(target.Y, 95.0f, 340.0f);
                desiredThrottle = dist > 560.0f ? 0.88f : (dist > 260.0f ? 0.58f : 0.36f);
                if (dist > 820.0f && _player.State.BoostEnergy > 55.0f) buttons |= InputButtons.Boost;

                float align = fwd.Dot((target - _player.GlobalPosition).Normalized());
                if (_rivalBurstTimer > 0.0f)
                {
                    _rivalBurstTimer -= dt;
                    if (dist < 680.0f && align > 0.92f) buttons |= InputButtons.FireGun;
                }
                else if (_rivalBurstCd <= 0.0f && dist < 640.0f && align > 0.94f)
                {
                    _rivalBurstTimer = 0.72f;
                    _rivalBurstCd = 1.65f;
                }

                if (_player.CombatState.HasFullLock && _player.CombatState.MissileCharges > 0 && _rivalMissileCd <= 0.0f && dist > 210.0f && dist < 850.0f)
                {
                    buttons |= InputButtons.FireMissile;
                    _rivalMissileCd = 8.0f;
                }
            }
        }

        if (_player.GlobalPosition.Y < 85.0f) target.Y = 175.0f;
        target.Y = Mathf.Clamp(target.Y, 95.0f, 340.0f);

        if (_player.CombatState.AbilityCooldownTimer <= 0.0f &&
            (_player.CombatState.Shield < 70.0f || _player.CombatState.IncomingMissileCount > 0))
        {
            buttons |= InputButtons.ShieldAbility;
        }

        Vector3 toT = (target - _player.GlobalPosition).Normalized();
        float pitch = Mathf.Clamp(toT.Dot(up) * 2.1f, -0.78f, 0.78f);
        float yaw = Mathf.Clamp(toT.Dot(right) * 1.9f, -0.78f, 0.78f);
        Vector3 flatFwd = new Vector3(fwd.X, 0.0f, fwd.Z).Normalized();
        Vector3 flatDst = new Vector3(toT.X, 0.0f, toT.Z).Normalized();
        float turnR = Mathf.Clamp(-flatFwd.Cross(flatDst).Y * 1.8f, -1.0f, 1.0f);
        float curBank = Mathf.Clamp(-b.X.Y, -1.0f, 1.0f);
        float roll = Mathf.Clamp((turnR * 0.50f - curBank) * 2.0f, -0.75f, 0.75f);
        float thrAxis = Mathf.Clamp((desiredThrottle - _player.State.Throttle) * 2.5f, -1.0f, 1.0f);

        _client.TestAgentFlightInput = new FlightInputSample(thrAxis, pitch, yaw, roll, (buttons & InputButtons.Boost) != 0);
        _client.TestAgentButtons = buttons;
    }

    // =========================================================================
    // 2. MULTI-CLIENT ENET LOAD SWARM (10 / 20 REAL UDP PEERS)
    // =========================================================================

    private void StartLoadSwarm()
    {
        GD.Print($"[LOAD SWARM] Launching {_loadClientCount} independent ENet UDP clients against {_host}:{_port} for {_durationSec:F0}s...");
        for (int i = 0; i < _loadClientCount; i++)
        {
            // Distribute orbit targets across Launch, Combat, Supply, and Far Perimeter so distance distribution is realistic!
            Vector3 orbitCenter = (i % 4) switch
            {
                0 => new Vector3(-350.0f + (i % 5) * 90.0f, 155.0f + (i % 3) * 24.0f, -140.0f),    // Launch Safe
                1 => new Vector3(-420.0f + (i % 5) * 180.0f, 180.0f + (i % 3) * 22.0f, -1180.0f),  // Combat Zone
                2 => new Vector3(-380.0f + (i % 5) * 160.0f, 195.0f + (i % 3) * 20.0f, -2220.0f),  // Supply Zone
                _ => new Vector3((i % 2 == 0 ? -1250.0f : 1250.0f), 210.0f, -1900.0f - (i % 3) * 300.0f) // Outer Airspace (>1400m)
            };

            ENetConnection enet = new();
            Error err = enet.CreateHost(maxPeers: 2, maxChannels: 2);
            if (err != Error.Ok)
            {
                GD.PrintErr($"[LOAD SWARM] Failed creating ENet client #{i}: {err}");
                continue;
            }
            ENetPacketPeer? peer = enet.ConnectToHost(_host, _port, channels: 2);
            peer?.SetTimeout(16, 4000, 10000);

            _swarm.Add(new LoadSwarmClient
            {
                Index = i,
                Callsign = $"Auto_{i + 1:00}",
                Token = $"swarm_{_port}_{i + 1:00}",
                Enet = enet,
                Peer = peer,
                OrbitTarget = orbitCenter
            });
        }
    }

    private void StepLoadSwarm(float dt)
    {
        _swarmElapsed += dt;
        foreach (LoadSwarmClient c in _swarm)
        {
            if (c.Enet == null) continue;
            while (true)
            {
                Godot.Collections.Array ev = c.Enet.Service(0);
                if (ev.Count == 0) break;
                ENetConnection.EventType t = (ENetConnection.EventType)(int)ev[0];
                if (t == ENetConnection.EventType.None) break;
                ENetPacketPeer? peer = ev[1].Obj as ENetPacketPeer;
                if (t == ENetConnection.EventType.Connect && peer != null)
                {
                    peer.Send(0, NetProtocol.WriteHello(NetProtocol.CurrentVersion, c.Token, c.Callsign), (int)ENetPacketPeer.FlagReliable);
                    c.Enet.Flush();
                }
                else if (t == ENetConnection.EventType.Receive && peer != null)
                {
                    while (peer.GetAvailablePacketCount() > 0)
                    {
                        byte[] raw = peer.GetPacket();
                        c.InboundBytes += raw.Length;
                        if (raw.Length == 0) continue;
                        using MemoryStream ms = new(raw);
                        using BinaryReader br = new(ms);
                        NetMsgType mt = (NetMsgType)br.ReadByte();
                        if (mt == NetMsgType.S2C_Welcome)
                        {
                            var w = NetProtocol.ReadWelcome(br);
                            c.Welcomed = true;
                            c.AssignedSlot = w.SlotIndex;
                            c.AssignedActorId = w.ActorId;
                            c.InboundSnapshots++;
                            c.LatestActorsInSnap = w.Snapshot.Actors.Count;
                        }
                        else if (mt == NetMsgType.S2C_WorldSnapshot)
                        {
                            WorldSnapshotPacket s = NetProtocol.ReadSnapshot(br);
                            c.InboundSnapshots++;
                            c.LatestActorsInSnap = s.Actors.Count;
                            foreach (ActorNetState a in s.Actors)
                            {
                                if (a.ActorId == c.AssignedActorId)
                                {
                                    c.LatestPos = a.Position;
                                    break;
                                }
                            }
                        }
                    }
                }
            }

            if (c.Welcomed && c.Peer != null)
            {
                c.ClientTick++;
                c.InputSeq++;
                // Gentle banking orbit around assigned sector point so aircraft spread across all zones
                float ang = (float)_swarmElapsed * 0.5f + c.Index * 0.7f;
                Vector3 desired = c.OrbitTarget + new Vector3(Mathf.Cos(ang) * 220.0f, 0.0f, Mathf.Sin(ang) * 220.0f);
                float yawCmd = Mathf.Clamp((desired.X - c.LatestPos.X) * 0.002f, -0.55f, 0.55f);
                float pitchCmd = Mathf.Clamp((desired.Y - c.LatestPos.Y) * 0.006f, -0.35f, 0.35f);
                ClientInputPacket pkt = new(c.InputSeq, c.ClientTick, 0.35f, pitchCmd, yawCmd, yawCmd * 0.3f, InputButtons.None);
                c.Peer.Send(1, NetProtocol.WriteInput(pkt), (int)ENetPacketPeer.FlagUnsequenced);
                c.Enet.Flush();
            }
        }

        if (_swarmElapsed >= _durationSec)
        {
            int welcomed = _swarm.Count(c => c.Welcomed);
            double totalKbps = _swarm.Sum(c => c.InboundBytes) / 1024.0 / Math.Max(0.1, _swarmElapsed);
            double perClientKbps = welcomed > 0 ? totalKbps / welcomed : 0.0;
            double avgSnapHz = welcomed > 0 ? _swarm.Average(c => c.InboundSnapshots / Math.Max(0.1, _swarmElapsed)) : 0.0;
            double avgActors = welcomed > 0 ? _swarm.Average(c => c.LatestActorsInSnap) : 0.0;

            GD.Print($"[LOAD SWARM SUMMARY] clients={welcomed}/{_loadClientCount} dur={_swarmElapsed:F1}s | in_per_client={perClientKbps:F2}KB/s | snap_hz={avgSnapHz:F1}Hz | avg_actors_per_snap={avgActors:F1}");
            GetTree().Quit(welcomed == _loadClientCount ? 0 : 1);
        }
    }

    // =========================================================================
    // 3. REAL RENDERED/PHYSICS BENCH CLIENT (MEASURES AUTHENTIC CLIENT FRAME TIME)
    // =========================================================================

    private void StartBenchClient()
    {
        _client!.SessionToken = _token;
        _client.TestAgentOverrideActive = true;
        _benchConnectIssued = false;
        _benchWallElapsed = 0.0;
        GD.Print($"[BENCH CLIENT] Armed real Godot client for {_host}:{_port} ({_durationSec:F0}s)...");
    }

    private void StepBenchClient(float dt)
    {
        if (_client == null || _player == null) return;
        _benchWallElapsed += dt;

        // Defer initial connect slightly so Metal first-frame shader compile never starves ENet handshake
        if (!_benchConnectIssued && _benchWallElapsed >= 0.4)
        {
            _benchConnectIssued = true;
            _client.ConnectToRoom(_host, _port, "BenchClient01");
            return;
        }

        if (_benchConnectIssued && !_benchJoined && _client.State == OnlineConnectionState.Disconnected && _benchWallElapsed < 8.0)
        {
            _client.ConnectToRoom(_host, _port, "BenchClient01");
            return;
        }

        if (_benchWallElapsed > _durationSec + 10.0)
        {
            GD.PrintErr($"[BENCH CLIENT] Timeout waiting for match/duration (joined={_benchJoined}, state={_client.State}).");
            GetTree().Quit(1);
            return;
        }

        if (_client.State != OnlineConnectionState.InMatch) return;

        _benchJoined = true;
        _benchElapsed += dt;

        // Fly gently across Archipelago Frontier between Launch -> Combat -> Supply
        float ang = (float)_benchElapsed * 0.35f;
        Vector3 waypoint = new(Mathf.Cos(ang) * 420.0f, 185.0f, -1180.0f + Mathf.Sin(ang) * 780.0f);
        SteerToward(waypoint, throttle: 0.72f, boost: false);

        if (_benchElapsed >= _durationSec)
        {
            double[] sorted = _frameMsSamples.Count > 0 ? _frameMsSamples.ToArray() : new[] { 0.0 };
            Array.Sort(sorted);
            double avgMs = sorted.Average();
            double p50Ms = sorted[sorted.Length / 2];
            double p95Ms = sorted[Mathf.Clamp((int)(sorted.Length * 0.95), 0, sorted.Length - 1)];
            double maxMs = sorted[^1];
            double fps = avgMs > 0.01 ? 1000.0 / avgMs : 0.0;
            string renderer = DisplayServer.GetName() == "headless" ? "headless" : RenderingServer.GetCurrentRenderingMethod();

            GD.Print(
                $"[BENCH CLIENT SUMMARY] renderer={renderer} dur={_benchElapsed:F1}s frames={sorted.Length} " +
                $"remoteProxies={_client.RemoteSlots.Count} ping={_client.CurrentPingMs}ms | " +
                $"fps={fps:F1} frame_avg={avgMs:F2}ms p50={p50Ms:F2}ms p95={p95Ms:F2}ms max={maxMs:F2}ms");

            _client.DisconnectFromServer(notifyServer: true, reason: string.Empty);
            GetTree().Quit(0);
        }
    }

    private void Assert(bool cond, string msg)
    {
        if (!cond)
        {
            _failed = true;
            GD.PrintErr($"[ENDLESS TEST FAIL '{_role}'] {msg}");
        }
    }
}
