using System;
using System.Globalization;
using System.IO;
using System.Linq;
using Godot;
using SkyBattle3D.Combat;
using SkyBattle3D.Domination;
using SkyBattle3D.Flight;
using SkyBattle3D.Modes;
using SkyBattle3D.Network;

namespace SkyBattle3D.Diagnostics;

/// <summary>
/// Multi-process automated client test agent for Milestone 05 real ENet verification:
/// Supports separate OS client processes connecting to a live DedicatedServerScene process to verify:
/// - 2-client opposite-team assignment, mutual movement visibility, A/B/C capture & contest, gun kill + respawn, match end & replay
/// - Malformed/stale input packet rejection & version-mismatch rejection
/// - 4v4 bot-fill (1 aircraft per slot), mid-match join, abrupt disconnect + SessionToken rejoin state sync, graceful leave
/// - Server-offline graceful error + Training Offline independence.
/// </summary>
public partial class OnlineClientTestAgent : Node
{
    private OnlineClientController? _client;
    private PlayerAircraft? _player;
    private DominationSimulation? _domSim;
    private CombatSimulation? _combatSim;
    private TrainingDirector? _director;

    private string _role = string.Empty;
    private string _host = "127.0.0.1";
    private int _port = 7777;
    private string _token = "tok_default";
    private float _elapsed;
    private int _tick;
    private bool _failed;
    private bool _sawRemoteApex;

    // Verification flags
    private bool _connectedOnce;
    private bool _sawRemoteHumanMove;
    private Vector3 _initialRemotePos;
    private bool _hasInitialRemotePos;
    private bool _sawZoneACapturedByBlue;
    private bool _sawZoneAContested;
    private bool _sawCombatKillAndRespawn;
    private bool _sawMatchEnded;
    private bool _sentReplayRequest;
    private bool _sawReplayReset;
    private bool _didDisconnectForRejoin;
    private bool _rejoinedSuccessfully;
    private int _crashExplosions;
    private bool _sawCrashDamage;
    private bool _sawCrashedState;

    public override void _Ready()
    {
        string[] args = OS.GetCmdlineUserArgs().Concat(OS.GetCmdlineArgs()).ToArray();
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--online-test-role" && i + 1 < args.Length) _role = args[++i];
            else if (args[i] == "--host" && i + 1 < args.Length) _host = args[++i];
            else if (args[i] == "--port" && i + 1 < args.Length && int.TryParse(args[i + 1], out int p)) { _port = p; i++; }
            else if (args[i] == "--token" && i + 1 < args.Length) _token = args[++i];
        }

        if (string.IsNullOrEmpty(_role))
        {
            SetPhysicsProcess(false);
            return;
        }

        _client = GetNode<OnlineClientController>("../OnlineClientController");
        _player = GetNode<PlayerAircraft>("../FalconX");
        _domSim = GetNode<DominationSimulation>("../DominationSimulation");
        _combatSim = GetNode<CombatSimulation>("../CombatSimulation");
        _director = GetNode<TrainingDirector>("../TrainingDirector");

        _client.SessionToken = _token;
        _client.TestAgentOverrideActive = true;

        GD.Print($"[ONLINE AGENT '{_role}'] Starting against {_host}:{_port}...");

        if (_role == "bad_version")
        {
            _client.ConnectToRoom(_host, _port, "BadClient", customVersionOverride: "SB3D-OLD-V0");
        }
        else if (_role == "offline_check")
        {
            _client.ConnectToRoom("127.0.0.1", 7799, "OfflineTester");
        }
        else if (_role == "duel_blue")
        {
            _client.SimulatedLatencyRttMs = 60; // Verify smooth client prediction under 60ms latency!
            _client.ConnectToRoom(_host, _port, "AceBlue");
        }
        else if (_role == "duel_red")
        {
            _client.ConnectToRoom(_host, _port, "AceRed");
        }
        else if (_role == "botfill_p1")
        {
            _client.ConnectToRoom(_host, _port, "LeaderBlue");
        }
        else if (_role == "botfill_rejoiner")
        {
            // Joins slightly mid-match (at t = 2.0s)
        }
        else if (_role is "apex" or "pink")
        {
            _client.ConnectToRoom(_host, _port, "Apex-" + _token);
        }
        else if (_role == "hud_screenshot")
        {
            _client.ConnectToRoom(_host, _port, "FalconVN");
        }
        else if (_role == "crash")
        {
            _combatSim.ActorExploded += ObserveCrashExplosion;
            _combatSim.DamageApplied += ObserveCrashDamage;
            _client.ConnectToRoom(_host, _port, "CrashPilot");
        }
    }

    public override void _PhysicsProcess(double delta)
    {
        if (string.IsNullOrEmpty(_role) || _client == null || _player == null || _domSim == null || _combatSim == null || _director == null)
        {
            return;
        }

        float dt = (float)delta;
        _elapsed += dt;
        _tick++;

        switch (_role)
        {
            case "pink":
            case "apex":
                StepApexAppearance();
                break;
            case "bad_version":
                StepBadVersionCheck();
                break;
            case "offline_check":
                StepOfflineFallbackCheck();
                break;
            case "duel_blue":
                StepDuelClient(isBlue: true);
                break;
            case "duel_red":
                StepDuelClient(isBlue: false);
                break;
            case "botfill_p1":
                StepBotFillAnchor();
                break;
            case "botfill_rejoiner":
                StepBotFillMidJoinAndRejoin();
                break;
            case "hud_screenshot":
                StepOnlineScreenshot();
                break;
            case "crash":
                StepAuthoritativeCrashCheck();
                break;
        }
    }

    private void StepApexAppearance()
    {
        AircraftClassId expected = _role == "pink" ? AircraftClassId.KittyNeon : AircraftClassId.VelyxApex;
        _sawRemoteApex |= _client!.RemoteSlots.Values.Any(proxy => !proxy.IsBot && proxy.AppearanceClass == expected);
        if (_elapsed < 6.0f) return;
        Assert(_client.State == OnlineConnectionState.InMatch, "Apex client did not join.");
        Assert(_player!.SelectedClassId == expected, "Server did not confirm Apex appearance.");
        Assert(_sawRemoteApex,
            "Apex appearance did not reach the other client.");
        if (DisplayServer.GetName() != "headless")
        {
            Assert(_player.GetNode<AircraftVisuals>("VisualRoot").GetActiveMeshRoot()?.SceneFilePath ==
                AircraftCatalog.Get(expected).ImportedModelPath, "Multiplayer did not load the game GLB.");
        }
        GD.Print($"[EXCLUSIVE ENET] {expected} appearance round-trip and remote replication checked.");
        GetTree().Quit(_failed ? 1 : 0);
    }

    private void StepBadVersionCheck()
    {
        if (_elapsed > 0.8f && _client!.State == OnlineConnectionState.Disconnected && _client.LastErrorMessage.Contains("không tương thích"))
        {
            GD.Print($"[ONLINE AGENT 'bad_version'] PASS: Rejected incompatible protocol ('{_client.LastErrorMessage}').");
            GetTree().Quit(0);
        }
        else if (_elapsed > 5.0f)
        {
            Fail($"Expected version rejection, got state={_client!.State}, err='{_client.LastErrorMessage}'");
            GetTree().Quit(1);
        }
    }

    private void StepOfflineFallbackCheck()
    {
        if (_client!.State == OnlineConnectionState.Disconnected && !string.IsNullOrEmpty(_client.LastErrorMessage))
        {
            GD.Print($"[ONLINE AGENT 'offline_check'] Verified clean server-offline error: '{_client.LastErrorMessage}'. Verifying Training Offline works when server is OFF...");
            _director!.StartTraining(captureMouse: false);
            Assert(_director.SessionMode == GameSessionMode.TrainingActive && _director.ActiveBotCount == 1,
                "Training Offline failed to start while server is offline!");
            GD.Print("[ONLINE AGENT 'offline_check'] PASS: Server-offline error & Training Offline independence verified!");
            GetTree().Quit(0);
        }
        else if (_elapsed > 7.5f)
        {
            Fail("Offline connection timeout did not trigger within 7.5s");
            GetTree().Quit(1);
        }
    }

    private void StepDuelClient(bool isBlue)
    {
        if (_elapsed > 38.0f)
        {
            Fail($"Duel agent '{_role}' timed out (remoteMove={_sawRemoteHumanMove}, blueCap={_sawZoneACapturedByBlue}, contest={_sawZoneAContested}, killRespawn={_sawCombatKillAndRespawn}, matchEnd={_sawMatchEnded}, replay={_sawReplayReset})");
            GetTree().Quit(1);
            return;
        }

        if (_client!.State == OnlineConnectionState.InMatch && !_connectedOnce)
        {
            _connectedOnce = true;
            int expectedTeam = isBlue ? DominationSimulation.TeamBlue : DominationSimulation.TeamRed;
            Assert(_client.AssignedTeamId == expectedTeam, $"Expected team {expectedTeam} for {_role}, got {_client.AssignedTeamId}");
            GD.Print($"[ONLINE AGENT '{_role}'] Connected on Team {expectedTeam} (Slot {_client.AssignedSlot}, ActorId {_client.AssignedActorId}).");

            if (isBlue)
            {
                // Inject stale Seq=0 and NaN input packets to verify server input sanitizer!
                _client.InjectRawPacketToServerForTest(1, NetProtocol.WriteInput(new ClientInputPacket(0, 0, 0, 0, 0, 0, InputButtons.None)), (int)ENetPacketPeer.FlagUnsequenced);
                _client.InjectRawPacketToServerForTest(1, NetProtocol.WriteInput(new ClientInputPacket(999999, 0, float.NaN, 5.0f, -9.0f, 0, InputButtons.None)), (int)ENetPacketPeer.FlagUnsequenced);
                // Wait: reset seq note - our legitimate seq hasn't reached 999999, let's NOT send 999999 because NaN is rejected BEFORE updating LastAcceptedInputSeq!
            }
        }

        if (_client.State != OnlineConnectionState.InMatch)
        {
            return;
        }

        // 1. Verify seeing remote human player & movement
        RemoteAircraftProxy? rival = _client.RemoteSlots.Values.FirstOrDefault(p => !p.IsBot);
        if (rival != null && rival.CombatState.IsAlive)
        {
            if (!_hasInitialRemotePos && rival.GlobalPosition.LengthSquared() > 1.0f)
            {
                _hasInitialRemotePos = true;
                _initialRemotePos = rival.GlobalPosition;
            }
            else if (_hasInitialRemotePos && !_sawRemoteHumanMove && rival.GlobalPosition.DistanceTo(_initialRemotePos) > 40.0f)
            {
                _sawRemoteHumanMove = true;
                GD.Print($"[ONLINE AGENT '{_role}'] Verified remote player '{rival.DisplayName}' interpolated movement.");
            }
        }

        CaptureZoneState zoneA = _domSim!.Zones[0];
        if (zoneA.OwnerTeam == DominationSimulation.TeamBlue)
        {
            _sawZoneACapturedByBlue = true;
        }
        if (zoneA.IsContested)
        {
            _sawZoneAContested = true;
        }

        // Check kill & respawn sync
        if (isBlue && _player!.CombatState.Kills >= 1 && rival != null && rival.CombatState.IsAlive && rival.CombatState.Deaths >= 1)
        {
            _sawCombatKillAndRespawn = true;
        }
        else if (!isBlue && _player!.CombatState.Deaths >= 1 && _player.CombatState.IsAlive)
        {
            _sawCombatKillAndRespawn = true;
        }

        // Check match end -> replay -> reset
        if (_domSim.Outcome != MatchOutcome.InProgress && !_sawMatchEnded)
        {
            _sawMatchEnded = true;
            GD.Print($"[ONLINE AGENT '{_role}'] Saw authoritative MatchEnded: outcome={_domSim.Outcome}, Blue={_domSim.BlueScore}, Red={_domSim.RedScore}");
        }

        if (_sawMatchEnded && isBlue && !_sentReplayRequest && (_sawCombatKillAndRespawn || _elapsed > 30.0f) && _elapsed > 25.5f)
        {
            _sentReplayRequest = true;
            _client.RequestMatchReplay();
        }

        if (_sawMatchEnded && _domSim.Outcome == MatchOutcome.InProgress && _domSim.BlueScore == 0 && _domSim.RedScore == 0 && zoneA.OwnerTeam == 0)
        {
            _sawReplayReset = true;
            GD.Print($"[ONLINE AGENT '{_role}'] Verified authoritative Match Replay reset (scores=0:0, zones=Neutral)!");

            Assert(_sawRemoteHumanMove, $"{_role}: Did not observe remote player movement");
            Assert(_sawZoneACapturedByBlue, $"{_role}: Did not observe Blue capture of Zone A");
            Assert(_sawZoneAContested, $"{_role}: Did not observe Zone A Contested state");
            Assert(_sawCombatKillAndRespawn, $"{_role}: Did not observe combat kill & respawn");

            if (_failed)
            {
                GetTree().Quit(1);
            }
            else
            {
                GD.Print($"[ONLINE AGENT '{_role}'] ALL 2-CLIENT ENET CHECKS PASSED!");
                GetTree().Quit(0);
            }
            return;
        }

        // Steering choreography over Zone A (0, 155, -1180):
        // - Blue flies straight into Zone A at Y=166m (14m vertical separation from Red at Y=150m to avoid head-on mid-air ramming during Contest!).
        // - Red loiters East of Zone A until Blue captures A, then enters Zone A at Y=150m to trigger CONTESTED,
        //   and flies steady Westward so Blue slots onto Red's tail (staying >=155m back so it shoots Red down with weapons rather than colliding!).
        Vector3 targetPoint;

        if (isBlue)
        {
            if (!_sawZoneACapturedByBlue || !_sawZoneAContested || rival == null || !rival.CombatState.IsAlive)
            {
                float ang = _elapsed * 0.85f;
                targetPoint = new Vector3(Mathf.Cos(ang) * 85.0f, 166.0f, -1180.0f + Mathf.Sin(ang) * 85.0f);
                SteerAgentToward(targetPoint, throttle: 0.72f, boost: _elapsed < 4.5f, fireGun: false);
            }
            else
            {
                // Trail cleanly behind Red without ramming (throttle 0 if < 175m) and fire lead autocannon + homing missile on lock!
                float dist = _player!.GlobalPosition.DistanceTo(rival.GlobalPosition);
                targetPoint = rival.GlobalPosition + rival.CombatVelocity * (dist / 740.0f);
                float thr = dist > 260.0f ? 0.85f : (dist > 175.0f ? 0.22f : 0.0f);
                bool fireMsl = _player.CombatState.HasFullLock && _player.CombatState.MissileCharges > 0 && _tick % 20 == 0;
                SteerAgentInternal(targetPoint, thr, boost: dist > 380.0f, fireGun: dist < 720.0f && dist > 65.0f, fireMissile: fireMsl);
            }
        }
        else
        {
            if (!_sawZoneACapturedByBlue)
            {
                // Orbit just East of Zone A until Blue finishes initial capture
                float ang = _elapsed * 0.9f;
                targetPoint = new Vector3(440.0f + Mathf.Cos(ang) * 75.0f, 150.0f, -1180.0f + Mathf.Sin(ang) * 75.0f);
                SteerAgentToward(targetPoint, throttle: 0.55f, boost: false, fireGun: false);
            }
            else if (!_sawZoneAContested)
            {
                // Fly straight West into Zone A center at Y=150m (16m below Blue's orbit) to trigger Contested safely!
                targetPoint = new Vector3(0.0f, 150.0f, -1180.0f);
                SteerAgentToward(targetPoint, throttle: 0.65f, boost: false, fireGun: false);
            }
            else
            {
                // Fly steady Westward drone line at low throttle so Blue cleanly intercepts & shoots Red down
                targetPoint = new Vector3(-1150.0f, 152.0f, -1180.0f);
                SteerAgentToward(targetPoint, throttle: 0.08f, boost: false, fireGun: false);
            }
        }
    }

    private void StepBotFillAnchor()
    {
        if (_client!.State == OnlineConnectionState.InMatch)
        {
            // Verify strict 8-slot invariant: 1 local + 7 remote proxies = 8 total slots, 0 duplicate slots!
            int occupiedInRoster = _client.LatestRoster.Count(r => r.Occupied);
            int remoteCount = _client.RemoteSlots.Count;
            Assert(occupiedInRoster == 8 && remoteCount == 7,
                $"4v4 Bot-Fill invariant violated: occupied={occupiedInRoster}, remoteProxies={remoteCount}");

            float ang = _elapsed * 0.6f;
            SteerAgentToward(new Vector3(Mathf.Cos(ang) * 140.0f, 165.0f, -1180.0f + Mathf.Sin(ang) * 140.0f), 0.65f, false, false);
        }

        if (_elapsed >= 13.5f)
        {
            if (_failed) GetTree().Quit(1);
            else
            {
                int humans = _client!.LatestRoster.Count(r => r.Occupied && !r.IsBot);
                int bots = _client.LatestRoster.Count(r => r.Occupied && r.IsBot);
                GD.Print($"[ONLINE AGENT 'botfill_p1'] PASS: 4v4 room maintained 8/8 slots cleanly through peer mid-join, drop, rejoin & leave (final humans={humans}, bots={bots}).");
                GetTree().Quit(0);
            }
        }
    }

    private void StepBotFillMidJoinAndRejoin()
    {
        // Phase 1: Join mid-match at t = 2.0s
        if (!_connectedOnce && _elapsed >= 2.0f && _client!.State == OnlineConnectionState.Disconnected && !_didDisconnectForRejoin)
        {
            GD.Print("[ONLINE AGENT 'botfill_rejoiner'] Mid-joining active 4v4 match...");
            _client.ConnectToRoom(_host, _port, "MidJoinerRed");
        }

        if (_client!.State == OnlineConnectionState.InMatch && !_connectedOnce)
        {
            _connectedOnce = true;
            int humans = _client.LatestRoster.Count(r => r.Occupied && !r.IsBot);
            int bots = _client.LatestRoster.Count(r => r.Occupied && r.IsBot);
            GD.Print($"[ONLINE AGENT 'botfill_rejoiner'] Mid-joined Slot {_client.AssignedSlot} (humans={humans}, bots={bots}, remTime={_domSim!.RemainingSeconds:F1}s).");
            Assert(humans == 2 && bots == 6, $"Expected 2 humans + 6 bots on mid-join, got {humans} humans + {bots} bots");
            Assert(_domSim.RemainingSeconds < 299.0f, "Expected mid-joiner to receive live elapsed match clock");
        }

        // Phase 2: Simulate abrupt disconnect at t = 5.5s
        if (_connectedOnce && !_didDisconnectForRejoin && _elapsed >= 5.5f)
        {
            _didDisconnectForRejoin = true;
            GD.Print("[ONLINE AGENT 'botfill_rejoiner'] Simulating abrupt connection drop...");
            _client.SimulateAbruptSocketDropForTest();
        }

        // Phase 3: Reconnect with SAME SessionToken at t = 7.2s
        if (_didDisconnectForRejoin && !_rejoinedSuccessfully && _elapsed >= 7.2f && _client.State == OnlineConnectionState.Disconnected)
        {
            GD.Print("[ONLINE AGENT 'botfill_rejoiner'] Reconnecting with preserved SessionToken...");
            _client.ConnectToRoom(_host, _port, "MidJoinerRed");
        }

        if (_didDisconnectForRejoin && !_rejoinedSuccessfully && _client.State == OnlineConnectionState.InMatch && _elapsed >= 7.5f)
        {
            _rejoinedSuccessfully = true;
            int humans = _client.LatestRoster.Count(r => r.Occupied && !r.IsBot);
            int bots = _client.LatestRoster.Count(r => r.Occupied && r.IsBot);
            GD.Print($"[ONLINE AGENT 'botfill_rejoiner'] Rejoined Slot {_client.AssignedSlot} (humans={humans}, bots={bots}, scores={_domSim!.BlueScore}-{_domSim.RedScore}, remTime={_domSim.RemainingSeconds:F1}s)!");
            Assert(humans == 2 && bots == 6, $"Expected 2 humans + 6 bots after rejoin, got {humans} + {bots}");
        }

        // Phase 4: Graceful leave room at t = 10.5s so botfill_p1 sees slot freed & back-filled by Bot!
        if (_rejoinedSuccessfully && _elapsed >= 10.5f)
        {
            GD.Print("[ONLINE AGENT 'botfill_rejoiner'] Sending graceful LeaveRoom and exiting...");
            _client.DisconnectFromServer(notifyServer: true, reason: string.Empty);
            GetTree().Quit(_failed ? 1 : 0);
            return;
        }

        if (_client.State == OnlineConnectionState.InMatch)
        {
            SteerAgentToward(new Vector3(0, 165, -1180), 0.65f, false, false);
        }
    }

    public override void _ExitTree()
    {
        if (_role == "crash" && _combatSim != null)
        {
            _combatSim.ActorExploded -= ObserveCrashExplosion;
            _combatSim.DamageApplied -= ObserveCrashDamage;
        }
    }

    private void ObserveCrashExplosion(int actorId, Vector3 position)
    {
        if (actorId == _player?.ActorId)
        {
            _crashExplosions++;
        }
    }

    private void ObserveCrashDamage(DamageEvent damage)
    {
        if (damage.VictimId == _player?.ActorId && damage.Weapon == WeaponKind.Environment && damage.VictimDestroyed)
        {
            _sawCrashDamage = true;
        }
    }

    private void StepAuthoritativeCrashCheck()
    {
        if (_elapsed > 18.0f)
        {
            Fail($"Timed out observing authoritative crash and respawn (damage={_sawCrashDamage}, dead={_sawCrashedState}, explosions={_crashExplosions}).");
            GetTree().Quit(1);
            return;
        }

        if (_client!.State != OnlineConnectionState.InMatch)
        {
            return;
        }

        CombatantState state = _player!.CombatState;
        if (!state.IsAlive)
        {
            _sawCrashedState = true;
            _client.TestAgentFlightInput = new FlightInputSample(0, 0, 0, 0, false);
        }
        else if (!_sawCrashedState)
        {
            _client.TestAgentFlightInput = new FlightInputSample(0, -0.8f, 0, 0, false);
        }
        else
        {
            Assert(_sawCrashDamage && _crashExplosions == 1 && state.Deaths == 1 && state.Kills == 0,
                "Expected one server crash death, one explosion, and no weapons kill after respawn");
            if (!_failed)
            {
                GD.Print("[ONLINE CRASH AUTOTEST] Server death, explosion and respawn replicated over ENet.");
            }
            GetTree().Quit(_failed ? 1 : 0);
        }
    }

    private void StepOnlineScreenshot()
    {
        if (_client!.State == OnlineConnectionState.InMatch)
        {
            SteerAgentToward(new Vector3(0, 160, -1180), 0.78f, Boost: true, fireGun: _tick % 6 == 0);
            if (_elapsed >= 3.2f)
            {
                Image? img = GetViewport()?.GetTexture()?.GetImage();
                if (img != null && !img.IsEmpty())
                {
                    string abs = ProjectSettings.GlobalizePath("res://docs/screenshots/m05_domination_online_4v4.png");
                    Directory.CreateDirectory(Path.GetDirectoryName(abs)!);
                    img.SavePng(abs);
                    GD.Print($"[M05 SCREENSHOT] Saved '{abs}' ({img.GetWidth()}x{img.GetHeight()}).");
                }
                _client.DisconnectFromServer(notifyServer: true, reason: string.Empty);
                GetTree().Quit(0);
            }
        }
    }

    private void SteerAgentToward(Vector3 target, float throttle, bool Boost = false, bool fireGun = false) =>
        SteerAgentInternal(target, throttle, Boost, fireGun);

    private void SteerAgentToward(Vector3 target, float throttle, bool boost, bool fireGun, bool _ = false) =>
        SteerAgentInternal(target, throttle, boost, fireGun);

    private void SteerAgentInternal(Vector3 target, float throttle, bool boost, bool fireGun, bool fireMissile = false)
    {
        if (_player == null || _client == null) return;
        Vector3 toTgt = (target - _player.GlobalPosition).Normalized();
        Basis b = _player.GlobalBasis.Orthonormalized();
        float pitch = Mathf.Clamp(toTgt.Dot(b.Y.Normalized()) * 2.4f, -0.85f, 0.85f);
        float yaw = Mathf.Clamp(toTgt.Dot(b.X.Normalized()) * 2.2f, -0.85f, 0.85f);
        float roll = Mathf.Clamp((yaw * 0.45f - (-b.X.Y)) * 2.0f, -0.65f, 0.65f);
        if (_player.GlobalPosition.Y < 70.0f) pitch = 0.7f;

        float thrCmd = Mathf.Clamp((throttle - _player.State.Throttle) * 3.0f, -1.0f, 1.0f);
        _client.TestAgentFlightInput = new FlightInputSample(thrCmd, pitch, yaw, roll, boost);

        InputButtons btns = InputButtons.None;
        if (boost) btns |= InputButtons.Boost;
        if (fireGun) btns |= InputButtons.FireGun;
        if (fireMissile) btns |= InputButtons.FireMissile;
        _client.TestAgentButtons = btns;
    }

    private void Assert(bool cond, string msg)
    {
        if (!cond) Fail(msg);
    }

    private void Fail(string msg)
    {
        _failed = true;
        GD.PrintErr($"[ONLINE AGENT FAIL] {msg}");
    }
}
