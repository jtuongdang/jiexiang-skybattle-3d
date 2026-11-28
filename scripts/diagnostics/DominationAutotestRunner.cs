using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Godot;
using SkyBattle3D.Combat;
using SkyBattle3D.Domination;
using SkyBattle3D.Flight;
using SkyBattle3D.Modes;
using SkyBattle3D.UI;
using SkyBattle3D.World;

namespace SkyBattle3D.Diagnostics;

/// <summary>
/// Automated verification & lightweight 4v4 M1 profiler for Milestone 04 (Domination Offline):
/// - "--autotest-domination": Verifies travel-time symmetry, 4v4 bot distribution, altitude ceiling,
///   neutral capture & scoring, contested freeze & score pause, ownership flip (Blue -> Neutral -> Red),
///   team friendly-fire immunity, team respawns, Draw tie-game resolution, Victory resolution, and Replay cleanup (~8s).
/// - "--benchmark-domination": Runs a clean 20s 1080p Forward+ Performance live 4v4 match (1 Player + 7 Bots = 8 jets, 0 PNG writes).
/// - "--capture-m04-shots": Captures a clean 1920x1080 in-match Domination HUD screenshot (~1.5s).
/// </summary>
public partial class DominationAutotestRunner : Node
{
    private PlayerAircraft? _player;
    private CombatSimulation? _combatSim;
    private DominationSimulation? _domSim;
    private CombatVfxManager? _vfx;
    private TrainingDirector? _director;
    private FlightHud? _hud;

    private bool _runFunctional;
    private bool _runBenchmark;
    private bool _benchmarkStdoutOnly;
    private bool _runScreenshots;

    private int _tick;
    private int _phase;
    private bool _failed;
    private int _scoreWhenContestedStarted;
    private float _progWhenContestedStarted;

    // Benchmark fields
    private float _warmup;
    private float _elapsed;
    private readonly List<double> _frameTimesMs = new(4096);
    private double _maxDrawCalls;
    private double _maxPrims;

    public override void _Ready()
    {
        string[] args = OS.GetCmdlineUserArgs().Concat(OS.GetCmdlineArgs()).ToArray();
        _runFunctional = args.Any(a => a == "--autotest-domination");
        _runBenchmark = args.Contains("--benchmark-domination");
        _benchmarkStdoutOnly = args.Contains("--benchmark-stdout-only");
        _runScreenshots = args.Any(a => a == "--capture-m04-shots");

        if (!_runFunctional && !_runBenchmark && !_runScreenshots)
        {
            SetPhysicsProcess(false);
            SetProcess(false);
            return;
        }

        _player = GetNodeOrNull<PlayerAircraft>("../FalconX");
        _combatSim = GetNodeOrNull<CombatSimulation>("../CombatSimulation");
        _domSim = GetNodeOrNull<DominationSimulation>("../DominationSimulation");
        _vfx = GetNodeOrNull<CombatVfxManager>("../CombatVfxManager");
        _director = GetNodeOrNull<TrainingDirector>("../TrainingDirector");
        _hud = GetNodeOrNull<FlightHud>("../FlightHud");

        if (_player == null || _combatSim == null || _domSim == null || _vfx == null || _director == null || _hud == null)
        {
            Fail("Missing M04 nodes in FlightTestScene.");
            GetTree().Quit(1);
            return;
        }

        if (_runFunctional)
        {
            GD.Print("[M04 AUTOTEST] Starting Domination 4v4 rules, AI distribution, contest, tie, and replay verification...");
            _director.StartDominationMatch(captureMouse: false);
            _player.ExternalInputOverrideActive = true;
            _player.ExternalInputSample = new FlightInputSample(0, 0, 0, 0, false);
        }
        else if (_runBenchmark)
        {
            DisplayServer.WindowSetVsyncMode(DisplayServer.VSyncMode.Disabled);
            _director.StartDominationMatch(captureMouse: false);
            _player.ExternalInputOverrideActive = true;
            GD.Print("[M04 BENCHMARK] Warmup 2.0s + 20.0s 4v4 Domination Benchmark (1 Player + 7 Bots, 1080p Forward+ Performance, 0 PNG writes)...");
        }
        else if (_runScreenshots)
        {
            _director.StartDominationMatch(captureMouse: false);
            _player.ExternalInputOverrideActive = true;
        }
    }

    public override void _Process(double delta)
    {
        if (!_runBenchmark || _warmup < 2.0f)
        {
            return;
        }

        if (delta > 0.0001 && delta < 2.0)
        {
            _frameTimesMs.Add(delta * 1000.0);
        }

        double dc = Performance.GetMonitor(Performance.Monitor.RenderTotalDrawCallsInFrame);
        double pr = Performance.GetMonitor(Performance.Monitor.RenderTotalPrimitivesInFrame);
        if (dc > _maxDrawCalls) _maxDrawCalls = dc;
        if (pr > _maxPrims) _maxPrims = pr;
    }

    public override void _PhysicsProcess(double delta)
    {
        float dt = (float)delta;
        _tick++;

        if (_runFunctional)
        {
            StepFunctionalTest();
        }
        else if (_runBenchmark)
        {
            StepBenchmark(dt);
        }
        else if (_runScreenshots)
        {
            StepScreenshots();
        }
    }

    private void StepFunctionalTest()
    {
        if (_player == null || _combatSim == null || _domSim == null || _director == null || _hud == null || _vfx == null)
        {
            return;
        }

        if (_tick > 1600)
        {
            Fail($"M04 functional test timed out at phase={_phase}, tick={_tick}");
            GetTree().Quit(1);
            return;
        }

        CaptureZoneState zoneA = _domSim.Zones[0];

        if (_phase == 0 && _tick == 6)
        {
            HashSet<byte> activeAirfields = new();
            if (_player.State.Departure is { } playerDeparture) activeAirfields.Add(playerDeparture.Airfield);
            foreach (BotAircraft bot in _director.SpawnedBots)
            {
                if (bot.Flight.Departure is { } botDeparture) activeAirfields.Add(botDeparture.Airfield);
            }
            Assert(activeAirfields.Count == LaunchAirfields.AirfieldCount, $"Expected eight separate runway departures, got {activeAirfields.Count}");
        }

        // Let the launch finish before teleporting aircraft into the combat test positions.
        if (_phase == 0 && _tick >= 6 && _player.State.Departure == null)
        {
            Assert(_director.ActiveBotCount == 7, $"Expected 7 bots in 4v4 Domination, got {_director.ActiveBotCount}");
            int blueBots = _director.SpawnedBots.Count(b => b.TeamId == DominationSimulation.TeamBlue);
            int redBots = _director.SpawnedBots.Count(b => b.TeamId == DominationSimulation.TeamRed);
            Assert(blueBots == 3 && redBots == 4, $"Expected 3 Blue bots + 4 Red bots, got {blueBots}v{redBots}");
            Assert(_player.CombatState.IsAlive && _player.CombatState.Deaths == 0 && _player.GlobalPosition.Y > 98 &&
                _director.SpawnedBots.All(bot => bot.CombatState.IsAlive && bot.CombatState.Deaths == 0 && bot.Flight.Departure == null),
                "All eight pilots should clear their runways without a collision.");

            // Measure and log default cruise flight times between spawns and A/B/C
            FlightConfig fc = _player.Config!;
            float defaultSpeed = Mathf.Lerp(fc.MinSpeed, fc.MaxThrottleSpeed, fc.InitialThrottle);
            RunwayDeparture blue = LaunchAirfields.ForTeam(DominationSimulation.TeamBlue, 0) with { ElapsedSeconds = RunwayDeparture.Duration };
            RunwayDeparture red = LaunchAirfields.ForTeam(DominationSimulation.TeamRed, 0) with { ElapsedSeconds = RunwayDeparture.Duration };
            float tBlueA = blue.Sample(out _).Origin.DistanceTo(DominationSimulation.ZoneACenter) / defaultSpeed + RunwayDeparture.Duration;
            float tRedA = red.Sample(out _).Origin.DistanceTo(DominationSimulation.ZoneACenter) / defaultSpeed + RunwayDeparture.Duration;
            float tBA = DominationSimulation.ZoneBCenter.DistanceTo(DominationSimulation.ZoneACenter) / defaultSpeed;
            float tAC = DominationSimulation.ZoneACenter.DistanceTo(DominationSimulation.ZoneCCenter) / defaultSpeed;
            float tBC = DominationSimulation.ZoneBCenter.DistanceTo(DominationSimulation.ZoneCCenter) / defaultSpeed;

            GD.Print($"[M04 TRAVEL TIMES @ default {defaultSpeed:F1}m/s ({defaultSpeed * 3.6f:F0}km/h)] BlueSpawn->A={tBlueA:F2}s, RedSpawn->A={tRedA:F2}s, B<->A={tBA:F2}s, A<->C={tAC:F2}s, B<->C={tBC:F2}s");
            Assert(Mathf.Abs(tBlueA - tRedA) < 0.05f, "Blue and Red spawn travel times to Point A must be balanced");

            int distinctRedZones = _director.SpawnedBots
                .Where(b => b.TeamId == DominationSimulation.TeamRed)
                .Select(b => b.AssignedZoneId)
                .Distinct()
                .Count();
            GD.Print($"[M04 AI SPREAD] Red team bots spread across {distinctRedZones} distinct capture zones on rollout.");
            Assert(distinctRedZones >= 2, "Expected bots to spread across multiple capture points instead of stacking 1 point");

            // Test Friendly Fire & Friendly Lock Immunity against Blue wingman Azure-02
            BotAircraft ally = _director.SpawnedBots.First(b => b.TeamId == DominationSimulation.TeamBlue);
            float allyShieldBefore = ally.CombatState.Shield;
            _player.GlobalPosition = ally.GlobalPosition - new Vector3(40.0f, 0.0f, 0.0f);
            _player.GlobalBasis = Basis.LookingAt(Vector3.Right, Vector3.Up);
            _combatSim.TryFireGun(_player.ActorId);

            // Park all bots temporarily far away at safe staging altitude so we can cleanly test Zone A state transitions
            ParkAllBotsOutOfZones();

            // Place Player ABOVE Zone A ceiling (Y = 380m > MaxAltitudeY = 320m)
            _player.GlobalPosition = new Vector3(ZoneACenterX(), 380.0f, ZoneACenterZ());
            _phase = 1;
            _tick = 6;
        }
        else if (_phase == 1 && _tick == 16)
        {
            BotAircraft ally = _director.SpawnedBots.First(b => b.TeamId == DominationSimulation.TeamBlue);
            Assert(Mathf.IsEqualApprox(ally.CombatState.Shield, _combatSim.Config.MaxShield), "Friendly fire must deal 0 damage to Blue allies!");
            Assert(_player.CombatState.CandidateTargetId != ally.ActorId, "Player lock-on must never target friendly Blue allies!");
            Assert(zoneA.BluePlanesInZone == 0 && zoneA.CaptureProgress01 == 0.0f, "Aircraft above 320m ceiling must NOT capture Zone A!");
            GD.Print("[M04 AUTOTEST] Verified friendly-fire immunity, friendly lock exclusion, and 320m capture altitude ceiling.");

            // Speed up capture rate temporarily in config so functional verification finishes in < 6 seconds
            _domSim.Config.CaptureSecondsSinglePlane = 1.2f;
            _domSim.Config.ScorePerZonePerSecond = 10.0f;
            _phase = 2;
        }
        else if (_phase == 2)
        {
            // Keep Player inside Zone A (Y = 150m) until Blue captures Zone A and scores points!
            ParkAllBotsOutOfZones();
            _player.GlobalPosition = new Vector3(ZoneACenterX(), 150.0f, ZoneACenterZ());

            if (zoneA.OwnerTeam == DominationSimulation.TeamBlue && _domSim.BlueScore >= 5)
            {
                GD.Print($"[M04 AUTOTEST] Verified Neutral -> Blue capture on Zone A and score gain (BlueScore={_domSim.BlueScore}).");
                _phase = 3;
            }
        }
        else if (_phase == 3)
        {
            // Bring 1 Red Bot INTO Zone A alongside Blue Player -> start Red capture slightly first, then Contest!
            ParkAllBotsOutOfZones();
            BotAircraft redBot = _director.SpawnedBots.First(b => b.TeamId == DominationSimulation.TeamRed);

            if (zoneA.CaptureProgress01 < 0.25f && !zoneA.IsContested)
            {
                // Let Red start contesting/stealing to 25% first while Player steps outside
                _player.GlobalPosition = new Vector3(-900.0f, 150.0f, -1180.0f);
                redBot.GlobalPosition = new Vector3(ZoneACenterX() + 20.0f, 150.0f, ZoneACenterZ());
            }
            else if (!zoneA.IsContested)
            {
                // Now put BOTH Blue Player and Red Bot inside Zone A -> CONTESTED!
                _player.GlobalPosition = new Vector3(ZoneACenterX() - 20.0f, 150.0f, ZoneACenterZ());
                redBot.GlobalPosition = new Vector3(ZoneACenterX() + 20.0f, 150.0f, ZoneACenterZ());
                _scoreWhenContestedStarted = _domSim.BlueScore;
                _progWhenContestedStarted = zoneA.CaptureProgress01;
                _phase = 4;
                _tick = 200;
            }
        }
        else if (_phase == 4)
        {
            ParkAllBotsOutOfZones();
            BotAircraft redBot = _director.SpawnedBots.First(b => b.TeamId == DominationSimulation.TeamRed);
            _player.GlobalPosition = new Vector3(ZoneACenterX() - 20.0f, 150.0f, ZoneACenterZ());
            redBot.GlobalPosition = new Vector3(ZoneACenterX() + 20.0f, 150.0f, ZoneACenterZ());

            if (_tick >= 220)
            {
                Assert(zoneA.IsContested, "Expected Zone A to be marked Contested when both Blue and Red are alive inside");
                Assert(Mathf.IsEqualApprox(zoneA.CaptureProgress01, _progWhenContestedStarted), "Expected capture progress to freeze while Contested");
                Assert(_domSim.BlueScore == _scoreWhenContestedStarted, "Expected point scoring from Zone A to pause while Contested");
                GD.Print("[M04 AUTOTEST] Verified Contested state freezes capture progress and pauses scoring.");
                _phase = 5;
            }
        }
        else if (_phase == 5)
        {
            // Move Blue Player out, leave Red Bot inside Zone A -> verify Ownership Flip (Blue -> Neutral -> Red)!
            ParkAllBotsOutOfZones();
            BotAircraft redBot = _director.SpawnedBots.First(b => b.TeamId == DominationSimulation.TeamRed);
            _player.GlobalPosition = new Vector3(-900.0f, 150.0f, -1180.0f);
            redBot.GlobalPosition = new Vector3(ZoneACenterX(), 150.0f, ZoneACenterZ());

            if (zoneA.OwnerTeam == DominationSimulation.TeamRed && _domSim.RedScore >= 3)
            {
                GD.Print($"[M04 AUTOTEST] Verified Zone A ownership flip to Red Team and Red scoring (RedScore={_domSim.RedScore}).");

                // Test Red Bot death & team-carrier respawn!
                _combatSim.ApplyDamageToActor(_player.ActorId, redBot, 2000.0f, WeaponKind.HomingMissile, redBot.GlobalPosition);
                Assert(!redBot.CombatState.IsAlive, "Expected Red bot destroyed by missile");
                _phase = 6;
            }
        }
        else if (_phase == 6)
        {
            ParkAllBotsOutOfZones();
            BotAircraft redBot = _director.SpawnedBots.First(b => b.TeamId == DominationSimulation.TeamRed);
            if (redBot.CombatState.IsAlive)
            {
                Assert(redBot.GlobalPosition.X > 900.0f, $"Expected Red bot to respawn at Eastern Red Carrier spawn, got {redBot.GlobalPosition}");
                GD.Print("[M04 AUTOTEST] Verified team-specific respawn position.");

                // Test Tie Game (Hòa điểm: Blue 120 == Red 120 at t -> 0)!
                _domSim.ForceScoresAndTimeForTest(120.0, 120.0, 0.04f);
                _phase = 7;
            }
        }
        else if (_phase == 7)
        {
            if (_director.SessionMode == GameSessionMode.DominationCompleted)
            {
                Assert(_domSim.Outcome == MatchOutcome.Draw, $"Expected Draw when scores are tied 120-120, got {_domSim.Outcome}");
                Assert(_hud.IsResultModalVisible, "Expected Domination Result Modal visible on match end");
                GD.Print("[M04 AUTOTEST] Verified Tie Game (Draw) resolution and Result Modal.");

                // Test Replay resets everything cleanly, then test Blue Victory resolution!
                _domSim.Config.CaptureSecondsSinglePlane = 8.0f;
                _domSim.Config.ScorePerZonePerSecond = 1.0f;
                _director.StartDominationMatch(captureMouse: false);
                _player.ExternalInputOverrideActive = true;

                Assert(_domSim.BlueScore == 0 && _domSim.RedScore == 0, "Expected scores reset to 0-0 on Replay");
                Assert(_player.State.Departure.HasValue && _director.SpawnedBots.All(bot => bot.Flight.Departure.HasValue),
                    "A new round should start with a runway departure for each pilot.");
                Assert(_domSim.Zones.All(z => z.OwnerTeam == DominationSimulation.TeamNeutral), "Expected all A/B/C zones Neutral on Replay");
                Assert(_combatSim.ActiveBullets.Count == 0 && _combatSim.ActiveMissiles.Count == 0 && _vfx.ActiveTransientCount == 0,
                    "Expected 100% of projectiles and VFX cleared on Domination Replay");

                _domSim.ForceScoresAndTimeForTest(185.0, 140.0, 0.04f);
                _phase = 8;
            }
        }
        else if (_phase == 8)
        {
            if (_director.SessionMode == GameSessionMode.DominationCompleted)
            {
                Assert(_domSim.Outcome == MatchOutcome.BlueVictory, $"Expected BlueVictory for 185-140, got {_domSim.Outcome}");
                GD.Print("[M04 AUTOTEST] Verified Replay reset and Victory resolution.");

                if (_failed)
                {
                    GD.PrintErr("[M04 AUTOTEST SUMMARY] FAILED.");
                    GetTree().Quit(1);
                }
                else
                {
                    GD.Print("[M04 AUTOTEST SUMMARY] ALL DOMINATION 4v4 RULES, AI SPREAD, CONTEST, FLIP, TIE & REPLAY CHECKS PASSED!");
                    GetTree().Quit(0);
                }
            }
        }
    }

    private void ParkAllBotsOutOfZones()
    {
        if (_director == null) return;
        for (int i = 0; i < _director.SpawnedBots.Count; i++)
        {
            BotAircraft b = _director.SpawnedBots[i];
            if (b.CombatState.IsAlive)
            {
                b.GlobalPosition = new Vector3(1200.0f, 220.0f + i * 25.0f, -1180.0f + i * 60.0f);
            }
        }
    }

    private static float ZoneACenterX() => DominationSimulation.ZoneACenter.X;
    private static float ZoneACenterZ() => DominationSimulation.ZoneACenter.Z;

    private void StepBenchmark(float dt)
    {
        if (_player == null || _combatSim == null || _domSim == null || _director == null)
        {
            return;
        }

        DrivePlayerDominationAutopilot();

        if (_warmup < 2.0f)
        {
            _warmup += dt;
            if (_warmup >= 2.0f)
            {
                _frameTimesMs.Clear();
                GD.Print("[M04 BENCHMARK] Recording 20s 4v4 Domination frame times...");
            }
            return;
        }

        _elapsed += dt;
        if (_elapsed >= 20.0f)
        {
            SetPhysicsProcess(false);
            SetProcess(false);

            List<double> sorted = _frameTimesMs.OrderBy(x => x).ToList();
            if (sorted.Count == 0)
            {
                GD.PrintErr("[DOMINATION BENCHMARK] No rendered frames collected.");
                GetTree().Quit(1);
                return;
            }

            double avgMs = sorted.Average();
            double avgFps = 1000.0 / Math.Max(0.001, avgMs);
            double p50 = sorted[(int)(sorted.Count * 0.50)];
            double p95 = sorted[(int)(sorted.Count * 0.95)];
            double p99 = sorted[(int)(sorted.Count * 0.99)];

            Viewport viewport = GetViewport();
            Vector2 outputSize = viewport.GetTexture()?.GetSize() ?? Vector2.Zero;
            float renderScale = viewport.Scaling3DScale;
            Vector2 renderSize = outputSize * renderScale;
            string preset = GetNodeOrNull<SkyBattle3D.World.AtmosphereController>("../AtmosphereController")?.CurrentPreset.ToString() ?? "unknown";
            string renderer = RenderingServer.GetCurrentRenderingMethod();
            string adapter = RenderingServer.GetVideoAdapterName();

            string summary = string.Format(
                CultureInfo.InvariantCulture,
                "[M04 DOMINATION BENCHMARK] device={0} | renderer={1} | preset={2} | vsync={3} | viewport={4:F0}x{5:F0} | render3d={6:F0}x{7:F0} (scale={8:F2}) | players=1 | bots={9} | frames={10} | avg_fps={11:F2} | avg_ms={12:F2} | p50_ms={13:F2} | p95_ms={14:F2} | p99_ms={15:F2} | max_ms={16:F2} | max_draw_calls={17:F0} | max_prims={18:F0}",
                adapter, renderer, preset, DisplayServer.WindowGetVsyncMode(), outputSize.X, outputSize.Y, renderSize.X, renderSize.Y,
                renderScale, _director.ActiveBotCount, sorted.Count, avgFps, avgMs, p50, p95, p99, sorted[^1], _maxDrawCalls, _maxPrims);

            GD.Print(summary);
            if (!_benchmarkStdoutOnly)
            {
                string reportDir = ProjectSettings.GlobalizePath("res://docs/benchmarks");
                Directory.CreateDirectory(reportDir);
                File.WriteAllText(Path.Combine(reportDir, "benchmark_m04_domination_4v4.txt"), summary + "\n");
            }
            GetTree().Quit(0);
        }
    }

    private void StepScreenshots()
    {
        if (_player == null || _domSim == null || _director == null || _combatSim == null)
        {
            return;
        }

        // Stage a rich mid-match 4v4 Domination snapshot showing Blue owning B, Contested A, Red capturing C!
        if (_tick == 12)
        {
            _domSim.ForceScoresAndTimeForTest(68.0, 54.0, 214.0f);
            _domSim.Zones[0].IsContested = true;
            _domSim.Zones[0].CaptureProgress01 = 0.58f;
            _domSim.Zones[0].CapturingTeam = DominationSimulation.TeamBlue;
            _domSim.Zones[1].OwnerTeam = DominationSimulation.TeamBlue;
            _domSim.Zones[2].OwnerTeam = DominationSimulation.TeamRed;

            // Frame player approaching Central Command Citadel A with Blue wingman & Red fighters in view!
            _player.GlobalPosition = new Vector3(-210.0f, 168.0f, -790.0f);
            Vector3 lookAtA = (new Vector3(10.0f, 125.0f, -1240.0f) - _player.GlobalPosition).Normalized();
            _player.GlobalBasis = Basis.LookingAt(lookAtA, Vector3.Up);

            BotAircraft blueAlly = _director.SpawnedBots.First(b => b.TeamId == DominationSimulation.TeamBlue);
            blueAlly.GlobalPosition = new Vector3(-95.0f, 156.0f, -960.0f);
            blueAlly.GlobalBasis = Basis.LookingAt(lookAtA, Vector3.Up);

            BotAircraft red1 = _director.SpawnedBots.First(b => b.TeamId == DominationSimulation.TeamRed);
            red1.GlobalPosition = new Vector3(25.0f, 148.0f, -1120.0f);
            red1.GlobalBasis = Basis.LookingAt(new Vector3(-0.6f, 0.05f, 0.8f).Normalized(), Vector3.Up);

            BotAircraft red2 = _director.SpawnedBots.Where(b => b.TeamId == DominationSimulation.TeamRed).Skip(1).First();
            red2.GlobalPosition = new Vector3(120.0f, 175.0f, -1320.0f);

            _combatSim.TryFireGun(_player.ActorId);
        }

        if (_tick == 16)
        {
            _domSim.Zones[0].IsContested = true;
            _combatSim.TryFireGun(_player.ActorId);
            Image? img = GetViewport()?.GetTexture()?.GetImage();
            if (img != null && !img.IsEmpty())
            {
                string abs = ProjectSettings.GlobalizePath("res://docs/screenshots/m04_domination_4v4_hud.png");
                Directory.CreateDirectory(Path.GetDirectoryName(abs)!);
                img.SavePng(abs);
                GD.Print($"[M04 SCREENSHOT] Saved '{abs}' ({img.GetWidth()}x{img.GetHeight()}).");
            }
            GetTree().Quit(0);
        }
    }

    private void DrivePlayerDominationAutopilot()
    {
        if (_player == null || _combatSim == null || _domSim == null) return;
        if (_player.CombatState.Health < 350.0f)
        {
            _combatSim.TryActivateShieldOvercharge(_player.ActorId);
            _player.CombatState.Health = 850.0f;
        }

        Vector3 goal = new(0.0f, 165.0f, -1180.0f); // Orbit & fight over Central Command Island A
        Vector3 toGoal = (goal - _player.GlobalPosition).Normalized();
        Basis b = _player.GlobalBasis.Orthonormalized();
        float pitch = Mathf.Clamp(toGoal.Dot(b.Y.Normalized()) * 2.0f, -0.65f, 0.65f);
        float yaw = Mathf.Clamp(toGoal.Dot(b.X.Normalized()) * 1.8f, -0.65f, 0.65f);
        float roll = Mathf.Clamp((yaw * 0.45f - (-b.X.Y)) * 1.8f, -0.55f, 0.55f);
        if (_player.GlobalPosition.Y < 75.0f) pitch = 0.6f;

        _player.ExternalInputSample = new FlightInputSample(0.65f, pitch, yaw, roll, BoostHeld: _tick % 200 < 35);
        if (_tick % 8 == 0) _combatSim.TryFireGun(_player.ActorId, aimDispersionDeg: 1.5f);
        if (_player.CombatState.HasFullLock) _combatSim.TryFireMissile(_player.ActorId);
    }

    private void Assert(bool cond, string msg)
    {
        if (!cond) Fail(msg);
    }

    private void Fail(string msg)
    {
        _failed = true;
        GD.PrintErr($"[M04 AUTOTEST FAIL] {msg}");
    }
}
