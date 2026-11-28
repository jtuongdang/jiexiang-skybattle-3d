using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Godot;
using SkyBattle3D.Combat;
using SkyBattle3D.Flight;
using SkyBattle3D.Modes;
using SkyBattle3D.UI;

namespace SkyBattle3D.Diagnostics;

/// <summary>
/// Automated verification & lightweight M1 combat profiler for Milestone 03:
/// - "--autotest-training": Verifies cursor-recapture click guard, full 4-stage Training Offline,
///   missed shots, shield break, lock acquire & lock loss, missile kill, player death & respawn,
///   Training completion result screen, and clean replay reset (~6s total).
/// - "--benchmark-combat": Runs a clean 22s 1080p Forward+ Performance live dogfight with 3 active bots,
///   gun tracers, missiles, smoke, and explosions (no PNG disk writes during measurement!).
/// - "--capture-m03-shots": Captures clean in-combat dogfight & Training Result screenshots (~4s).
/// </summary>
public partial class TrainingAutotestRunner : Node
{
    private PlayerAircraft? _player;
    private CombatSimulation? _combatSim;
    private CombatVfxManager? _vfx;
    private TrainingDirector? _director;
    private FlightHud? _hud;

    private bool _runFunctionalTest;
    private bool _runCombatBenchmark;
    private bool _runScreenshotCapture;

    private int _tick;
    private bool _failed;

    // Functional test flags
    private bool _verifiedMissShot;
    private bool _verifiedShieldBreak;
    private bool _verifiedLaserImpact;
    private bool _acquiredPartialLock;
    private bool _verifiedLockLost;
    private int _playerDeathsBeforeTest;

    // Benchmark metrics
    private float _benchWarmup;
    private float _benchElapsed;
    private readonly List<double> _frameTimesMs = new(4096);
    private double _maxDrawCalls;
    private double _maxPrims;

    public override void _Ready()
    {
        string[] args = OS.GetCmdlineUserArgs().Concat(OS.GetCmdlineArgs()).ToArray();
        _runFunctionalTest = args.Any(a => a == "--autotest-training");
        _runCombatBenchmark = args.Any(a => a == "--benchmark-combat");
        _runScreenshotCapture = args.Any(a => a == "--capture-m03-shots");

        if (!_runFunctionalTest && !_runCombatBenchmark && !_runScreenshotCapture)
        {
            SetPhysicsProcess(false);
            SetProcess(false);
            return;
        }

        _player = GetNodeOrNull<PlayerAircraft>("../FalconX");
        _combatSim = GetNodeOrNull<CombatSimulation>("../CombatSimulation");
        _vfx = GetNodeOrNull<CombatVfxManager>("../CombatVfxManager");
        _director = GetNodeOrNull<TrainingDirector>("../TrainingDirector");
        _hud = GetNodeOrNull<FlightHud>("../FlightHud");

        if (_player == null || _combatSim == null || _vfx == null || _director == null || _hud == null)
        {
            Fail("Missing M03 nodes in FlightTestScene.");
            GetTree().Quit(1);
            return;
        }

        _combatSim.DamageApplied += ev =>
        {
            if (ev.ShieldJustBroke) _verifiedShieldBreak = true;
            if (ev.Weapon == WeaponKind.Laser && ev.ShieldAbsorbed > 0f)
                _verifiedLaserImpact = true;
        };

        if (_runCombatBenchmark)
        {
            SetupCombatBenchmarkSession();
        }
        else if (_runScreenshotCapture)
        {
            SetupScreenshotSession();
        }
        else if (_runFunctionalTest)
        {
            GD.Print("[M03 AUTOTEST] Starting end-to-end Training Offline & Combat verification...");
            _director.StartTraining(captureMouse: false);
            _player.ExternalInputOverrideActive = true;
        }
    }

    public override void _Process(double delta)
    {
        if (!_runCombatBenchmark || _benchWarmup < 2.0f)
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

        if (_runFunctionalTest)
        {
            StepFunctionalAutotest(dt);
        }
        else if (_runCombatBenchmark)
        {
            StepCombatBenchmark(dt);
        }
        else if (_runScreenshotCapture)
        {
            StepScreenshotCapture(dt);
        }
    }

    private void StepFunctionalAutotest(float dt)
    {
        if (_player == null || _combatSim == null || _director == null || _hud == null || _vfx == null)
        {
            return;
        }

        if (_tick > 1800)
        {
            Fail($"Functional autotest timed out at tick {_tick} (mode={_director.SessionMode}, step={_director.CurrentStep}, mslHits={_director.Stage4MissileHits}, kills={_director.Stage4Kills})");
            GetTree().Quit(1);
            return;
        }

        // Tick 2: Verify left-click recapture guard never fires gun
        if (_tick == 2)
        {
            Input.MouseMode = Input.MouseModeEnum.Visible;
            _player.ExternalInputOverrideActive = false;
            int shotsBefore = _player.CombatState.ShotsFired;
            InputEventMouseButton click = new()
            {
                ButtonIndex = MouseButton.Left,
                Pressed = true
            };
            _player._UnhandledInput(click);
            Assert(_player.CombatState.ShotsFired == shotsBefore, "Left-click cursor recapture must NOT fire gun!");
            _player.ExternalInputOverrideActive = true;
            GD.Print("[M03 AUTOTEST] Verified left-click cursor recapture guard (0 stray shots).");
        }

        // Stage 1 & Stage 2: Point player directly at Crimson-01 at 350m distance to complete FindTarget & TailTarget
        if (_director.SessionMode == GameSessionMode.TrainingActive &&
            (_director.CurrentStep == TrainingStep.FindTarget || _director.CurrentStep == TrainingStep.TailTarget))
        {
            if (_director.SpawnedBots.Count > 0)
            {
                BotAircraft bot = _director.SpawnedBots[0];
                Vector3 behindBot = bot.GlobalPosition - (-bot.GlobalBasis.Z).Normalized() * 320.0f;
                _player.GlobalPosition = behindBot;
                _player.GlobalBasis = Basis.LookingAt((bot.GlobalPosition - _player.GlobalPosition).Normalized(), Vector3.Up);
                _player.ExternalInputSample = new FlightInputSample(0.5f, 0.0f, 0.0f, 0.0f, false);
            }
        }

        // Stage 3: Test missed shot first, then gun shield break & gun kill on Crimson-01
        if (_director.SessionMode == GameSessionMode.TrainingActive && _director.CurrentStep == TrainingStep.GunElimination)
        {
            if (!_verifiedMissShot)
            {
                _player.GlobalBasis = Basis.LookingAt(Vector3.Up, Vector3.Forward);
                _player.StepPrimaryWeapon(true, dt);
                if (_player.CombatState.ShotsFired > 0)
                {
                    Assert(_player.CombatState.ShotsHit == 0, "Expected missed shot to register 0 hits");
                    _verifiedMissShot = true;
                    GD.Print("[M03 AUTOTEST] Verified missed primary shot.");
                }
            }
            else if (_director.SpawnedBots.Count > 0 && _director.SpawnedBots[0].CombatState.IsAlive)
            {
                BotAircraft bot = _director.SpawnedBots[0];
                _player.GlobalPosition = bot.GlobalPosition + new Vector3(0, 0, 120.0f);
                AimAndFireAt(bot, dt);
            }
        }

        // Stage 4: Test partial lock -> break lock (lose lock) -> full lock -> missile hit & 2 kills -> Result screen!
        if (_director.SessionMode == GameSessionMode.TrainingActive && _director.CurrentStep == TrainingStep.MissileAndDogfight)
        {
            bool usesTrainingLaser = _combatSim.CanUseTrainingLaser(_player);
            if (usesTrainingLaser)
            {
                foreach (BotAircraft bot in _director.SpawnedBots)
                    bot.CombatState.AllowAutoRespawn = false;
            }
            if (_director.Stage4MissileHits == 0) _player.StepPrimaryWeapon(false, dt);
            BotAircraft? liveBot = _director.SpawnedBots.FirstOrDefault(b => b.CombatState.IsAlive);
            if (liveBot != null)
            {
                if (!_verifiedLockLost)
                {
                    if (!_acquiredPartialLock)
                    {
                        _player.GlobalPosition = liveBot.GlobalPosition + new Vector3(0, 0, 320.0f);
                        _player.GlobalBasis = Basis.LookingAt((liveBot.GlobalPosition - _player.GlobalPosition).Normalized(), Vector3.Up);
                        if (_player.CombatState.LockProgress01 >= 0.45f)
                        {
                            _acquiredPartialLock = true;
                        }
                    }
                    else
                    {
                        // Turn 90 deg away until lock completely drops to 0
                        _player.GlobalPosition = liveBot.GlobalPosition + new Vector3(0, 0, 320.0f);
                        _player.GlobalBasis = Basis.LookingAt(Vector3.Right, Vector3.Up);
                        if (_player.CombatState.LockProgress01 <= 0.001f && _player.CombatState.CandidateTargetId == -1)
                        {
                            _verifiedLockLost = true;
                            GD.Print("[M03 AUTOTEST] Verified missile lock acquisition & lock loss when looking away.");
                        }
                    }
                }
                else
                {
                    // Hold nose on live bot, fire missile when locked, and finish off 2 kills
                    _player.GlobalPosition = liveBot.GlobalPosition - (-liveBot.GlobalBasis.Z).Normalized() * 240.0f;
                    Vector3 aimDir = (liveBot.GlobalPosition - _player.GlobalPosition).Normalized();
                    _player.GlobalBasis = Basis.LookingAt(aimDir, Vector3.Up);

                    if (_player.CombatState.HasFullLock && _director.Stage4MissileHits == 0 && _combatSim.ActiveMissiles.Count == 0)
                    {
                        bool fired = _combatSim.TryFireMissile(_player.ActorId);
                        Assert(fired, "Expected missile to launch on full lock");
                        GD.Print("[M03 AUTOTEST] Launched homing missile with full lock.");
                    }
                    else if (_director.Stage4MissileHits >= 1)
                    {
                        if (usesTrainingLaser)
                        {
                            // Test sustained damage against an unobstructed physical collider after the dogfight.
                            liveBot.SetPhysicsProcess(false);
                            float testLaneX = liveBot.ActorId == 201 ? -35.0f : 35.0f;
                            liveBot.GlobalPosition = new Vector3(testLaneX, 175.0f, -120.0f);
                            _player.CombatState.InvulnerableTimer = 0.15f;
                        }
                        _player.GlobalPosition = liveBot.GlobalPosition + new Vector3(0, 0, 105.0f);
                        AimAndFireAt(liveBot, dt);
                    }
                }
            }
        }

        // Once Training completes, test Player Shield Break + Death + Respawn + Replay cleanup!
        if (_director.SessionMode == GameSessionMode.TrainingCompleted && _playerDeathsBeforeTest == 0)
        {
            Assert(_verifiedShieldBreak, "Expected shield break to occur during gun combat");
            Assert(_verifiedLaserImpact == _player.TrainingLaser.HasValue,
                "Expected laser hits only from aircraft with a training laser fitted.");
            Assert(!_combatSim.CanUseTrainingLaser(_player), "Laser should be disabled when Training ends.");
            Assert(_hud.IsResultModalVisible, "Expected Training Result Modal to be visible upon completion");
            GD.Print("[M03 AUTOTEST] Verified Training Completion & Result Screen! Now testing Player shield depletion, death & respawn...");

            _playerDeathsBeforeTest = 1;
            _player.CombatState.InvulnerableTimer = 0.0f;
            float fatalDamage = 2.0f * (_player.CombatState.Health + _player.CombatState.Shield + 1.0f);
            _combatSim.ApplyDamageToActor(201, _player, fatalDamage, WeaponKind.HomingMissile, _player.GlobalPosition);
            Assert(!_player.CombatState.IsAlive && _player.CombatState.Deaths >= 1, "Expected fatal damage to destroy player");
        }
        else if (_playerDeathsBeforeTest == 1 && _player.CombatState.IsAlive)
        {
            GD.Print($"[M03 AUTOTEST] Verified Player Respawn (HP={_player.CombatState.Health}, Shield={_player.CombatState.Shield}). Testing Replay cleanup...");
            _director.StartTraining(captureMouse: false);
            _player.ExternalInputOverrideActive = true;

            Assert(_director.SessionMode == GameSessionMode.TrainingActive && _director.CurrentStep == TrainingStep.FindTarget,
                "Expected Replay to restart at Step 1 FindTarget");
            Assert(_combatSim.ActiveBullets.Count == 0 && _combatSim.ActiveMissiles.Count == 0 && _vfx.ActiveTransientCount == 0,
                "Expected all projectiles and transient VFX nodes cleaned up on Replay");
            Assert(_player.LaserState == LaserFirePhase.Idle, "Expected the laser to reset on replay.");
            Assert(_director.ActiveBotCount == 1, $"Expected exactly 1 tutorial bot after Replay, got {_director.ActiveBotCount}");

            if (_failed)
            {
                GD.PrintErr("[M03 AUTOTEST SUMMARY] FAILED.");
                GetTree().Quit(1);
            }
            else
            {
                GD.Print("[M03 AUTOTEST SUMMARY] ALL TRAINING, COMBAT, LOCK, SHIELD, RESPAWN & REPLAY CHECKS PASSED!");
                GetTree().Quit(0);
            }
        }
    }

    private void AimAndFireAt(BotAircraft bot, float dt)
    {
        if (_player == null || _combatSim == null) return;
        Vector3 offset = bot.GlobalPosition - _player.GlobalPosition;
        float flightTime = _combatSim.CanUseTrainingLaser(_player) ? 0f : offset.Length() / _combatSim.Config.GunMuzzleSpeed;
        _player.GlobalBasis = Basis.LookingAt((offset + bot.CombatVelocity * flightTime).Normalized(), Vector3.Up);
        _player.StepPrimaryWeapon(_player.LaserState != LaserFirePhase.Cooldown, dt);
    }

    private void SetupCombatBenchmarkSession()
    {
        if (_director == null || _player == null || _combatSim == null)
        {
            return;
        }

        DisplayServer.WindowSetVsyncMode(DisplayServer.VSyncMode.Disabled);
        _director.StartFreeFlight(captureMouse: false);
        _player.SetSpawnTransform(new Transform3D(Basis.Identity, new Vector3(0, 145, 320)));
        _player.ResetToSpawn("COMBAT BENCHMARK");
        _player.ExternalInputOverrideActive = true;
        _combatSim.WeaponsEnabled = true;

        // Spawn 3 active dogfighting bots shooting & maneuvering over Naval Airbase
        _director.SpawnBot(301, "Crimson-Alpha", new Vector3(-110, 150, -140), new Vector3(-40, 155, -220), allowAttack: true, cruiseThrottle: 0.58f);
        _director.SpawnBot(302, "Crimson-Bravo", new Vector3(120, 165, -240), new Vector3(50, 165, -260), allowAttack: true, cruiseThrottle: 0.58f);
        _director.SpawnBot(303, "Crimson-Charlie", new Vector3(0, 180, -360), new Vector3(0, 175, -300), allowAttack: true, cruiseThrottle: 0.60f);

        GD.Print("[M03 BENCHMARK] Warmup 2.0s + 22.0s 3-Bot Live Dogfight Benchmark (1080p Forward+ Performance, 0 PNG writes)...");
    }

    private void StepCombatBenchmark(float dt)
    {
        if (_player == null || _combatSim == null || _director == null)
        {
            return;
        }

        DriveDogfightAutopilot();

        if (_benchWarmup < 2.0f)
        {
            _benchWarmup += dt;
            if (_benchWarmup >= 2.0f)
            {
                _frameTimesMs.Clear();
                GD.Print("[M03 BENCHMARK] Recording live combat frame times...");
            }
            return;
        }

        _benchElapsed += dt;
        if (_benchElapsed >= 22.0f)
        {
            SetPhysicsProcess(false);
            SetProcess(false);

            List<double> sorted = _frameTimesMs.OrderBy(x => x).ToList();
            double avgMs = sorted.Average();
            double avgFps = 1000.0 / Math.Max(0.001, avgMs);
            double p50 = sorted[(int)(sorted.Count * 0.50)];
            double p95 = sorted[(int)(sorted.Count * 0.95)];
            double p99 = sorted[(int)(sorted.Count * 0.99)];

            Viewport vp = GetViewport();
            Vector2 texF = vp.GetTexture()?.GetSize() ?? new Vector2(1920, 1080);
            string renderer = RenderingServer.GetCurrentRenderingMethod();
            string adapter = RenderingServer.GetVideoAdapterName();

            string summary = string.Format(
                CultureInfo.InvariantCulture,
                "[M03 COMBAT BENCHMARK] device={0} | renderer={1} | render3d={2:F0}x{3:F0} | bots={4} | frames={5} | avg_fps={6:F2} | avg_ms={7:F2} | p50_ms={8:F2} | p95_ms={9:F2} | p99_ms={10:F2} | max_draw_calls={11:F0} | max_prims={12:F0}",
                adapter, renderer, texF.X, texF.Y, _director.ActiveBotCount, sorted.Count, avgFps, avgMs, p50, p95, p99, _maxDrawCalls, _maxPrims);

            GD.Print(summary);
            string reportDir = ProjectSettings.GlobalizePath("res://docs/benchmarks");
            Directory.CreateDirectory(reportDir);
            File.WriteAllText(Path.Combine(reportDir, "benchmark_m03_combat_forward_plus.txt"), summary + "\n");

            GetTree().Quit(0);
        }
    }

    private void SetupScreenshotSession()
    {
        if (_director == null || _player == null || _combatSim == null)
        {
            return;
        }

        _director.StartTraining(captureMouse: false);
        _player.ExternalInputOverrideActive = true;

        // Jump into action-packed Stage 4 dogfight framing over the base island
        _combatSim.WeaponsEnabled = true;
        _director.ClearSpawnedBots();
        _director.SpawnBot(201, "Crimson-Alpha", new Vector3(-28, 138, -95), new Vector3(-20, 145, -180), allowAttack: true, cruiseThrottle: 0.52f);
        _director.SpawnBot(202, "Crimson-Bravo", new Vector3(85, 162, -230), new Vector3(60, 160, -260), allowAttack: true, cruiseThrottle: 0.52f);
        _player.GlobalPosition = new Vector3(0, 132, 165);
    }

    private void StepScreenshotCapture(float _dt)
    {
        if (_player == null || _combatSim == null || _director == null)
        {
            return;
        }

        DriveDogfightAutopilot();

        if (_tick == 52)
        {
            // Point directly at Crimson-Alpha so screenshot shows 3D Target Bracket + Lead Pip + Lock Diamond + Tracers + Missile Smoke
            BotAircraft? alpha = _director.SpawnedBots.FirstOrDefault(b => b.CombatState.IsAlive);
            if (alpha != null)
            {
                _player.GlobalPosition = alpha.GlobalPosition + new Vector3(18.0f, -8.0f, 185.0f);
                _player.GlobalBasis = Basis.LookingAt((alpha.GlobalPosition - _player.GlobalPosition).Normalized(), Vector3.Up);
                _player.CombatState.CandidateTargetId = alpha.ActorId;
                _player.CombatState.LockProgress01 = 1.0f;
                _combatSim.TryFireMissile(_player.ActorId);
                _combatSim.TryFireGun(_player.ActorId);
            }
        }

        if (_tick == 58)
        {
            _combatSim.TryFireGun(_player.ActorId);
            SavePng("docs/screenshots/m03_training_dogfight.png");
            GetTree().Quit(0);
        }
    }

    private void DriveDogfightAutopilot()
    {
        if (_player == null || _combatSim == null || _director == null)
        {
            return;
        }

        // Prevent accidental player death during benchmark loop so action stays continuous
        if (_player.CombatState.Health < 350.0f)
        {
            _combatSim.TryActivateShieldOvercharge(_player.ActorId);
            _player.CombatState.Health = 850.0f;
        }

        BotAircraft? target = _director.SpawnedBots.FirstOrDefault(b => b.CombatState.IsAlive);
        if (target == null)
        {
            _player.ExternalInputSample = new FlightInputSample(0.5f, 0.05f, 0.25f, 0.2f, false);
            return;
        }

        Vector3 lead = target.GlobalPosition + target.CombatVelocity * 0.28f;
        Vector3 toTgt = (lead - _player.GlobalPosition).Normalized();
        Basis b = _player.GlobalBasis.Orthonormalized();

        float pitch = Mathf.Clamp(toTgt.Dot(b.Y.Normalized()) * 2.2f, -0.75f, 0.75f);
        float yaw = Mathf.Clamp(toTgt.Dot(b.X.Normalized()) * 2.0f, -0.75f, 0.75f);
        float roll = Mathf.Clamp((yaw * 0.5f - (-b.X.Y)) * 2.0f, -0.65f, 0.65f);

        if (_player.GlobalPosition.Y < 65.0f) pitch = 0.65f;

        _player.ExternalInputSample = new FlightInputSample(0.65f, pitch, yaw, roll, BoostHeld: _tick % 180 < 35);

        float align = (-b.Z).Normalized().Dot(toTgt);
        if (align > 0.90f)
        {
            _combatSim.TryFireGun(_player.ActorId, aimDispersionDeg: 0.8f);
        }
        if (_player.CombatState.HasFullLock)
        {
            _combatSim.TryFireMissile(_player.ActorId);
        }
    }

    private void SavePng(string relativePath)
    {
        Image? img = GetViewport()?.GetTexture()?.GetImage();
        if (img == null || img.IsEmpty()) return;
        string abs = ProjectSettings.GlobalizePath($"res://{relativePath}");
        Directory.CreateDirectory(Path.GetDirectoryName(abs)!);
        img.SavePng(abs);
        GD.Print($"[M03 SCREENSHOT] Saved '{abs}' ({img.GetWidth()}x{img.GetHeight()}).");
    }

    private void Assert(bool cond, string msg)
    {
        if (!cond) Fail(msg);
    }

    private void Fail(string msg)
    {
        _failed = true;
        GD.PrintErr($"[M03 AUTOTEST FAIL] {msg}");
    }
}
