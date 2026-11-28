using System.IO;
using System.Linq;
using Godot;
using SkyBattle3D.Combat;
using SkyBattle3D.Modes;
using SkyBattle3D.Camera;
using SkyBattle3D.Flight;

namespace SkyBattle3D.Diagnostics;

/// <summary>
/// Optional automated smoke-test and screenshot capture runner.
/// Remains completely inactive during normal F5/F6 play; runs only when "--autotest-flight" is passed in user CLI args.
/// </summary>
public partial class FlightAutotestRunner : Node
{
    private PlayerAircraft? _aircraft;
    private AircraftVisuals? _visuals;
    private ChaseCamera? _cameraRig;

    private int _tick;
    private bool _active;
    private bool _failed;
    private bool _capturedSpawnShot;
    private bool _capturedBoostShot;
    private float _speedBeforeBoost;
    private readonly record struct CrashCase(string Name, Vector3 Start, Vector3 Direction, bool HitsAircraft = false);

    private CrashCase[] _crashCases = System.Array.Empty<CrashCase>();
    private CombatSimulation? _combat;
    private BotAircraft? _collisionBot;
    private int _caseIndex;
    private int _caseStartedAt;
    private int _deathsBeforeCrash;
    private int _playerExplosions;
    private int _botExplosions;
    private bool _observedDeath;

    public override void _Ready()
    {
        string[] args = OS.GetCmdlineUserArgs().Concat(OS.GetCmdlineArgs()).ToArray();
        _active = args.Any(a => a == "--autotest-flight");
        if (!_active)
        {
            SetPhysicsProcess(false);
            SetProcess(false);
            return;
        }

        GD.Print("[AUTOTEST] Starting SkyBattle 3D flight prototype verification...");
        _aircraft = GetNodeOrNull<PlayerAircraft>("../FalconX");
        _visuals = _aircraft?.GetNodeOrNull<AircraftVisuals>("VisualRoot");
        _cameraRig = GetNodeOrNull<ChaseCamera>("../ChaseCameraRig");

        if (_aircraft == null || _visuals == null || _cameraRig == null)
        {
            Fail("Missing FalconX, VisualRoot, or ChaseCameraRig node in FlightTestScene.");
            return;
        }

        _combat = GetNode<CombatSimulation>("../CombatSimulation");
        _combat.ActorExploded += OnExplosion;
        _aircraft.ExternalInputOverrideActive = true;
        _aircraft.ExternalInputSample = new FlightInputSample(0, 0, 0, 0, false);
    }

    public override void _ExitTree()
    {
        if (_combat != null)
        {
            _combat.ActorExploded -= OnExplosion;
        }
    }

    private void OnExplosion(int actorId, Vector3 position)
    {
        if (_aircraft?.ActorId == actorId) _playerExplosions++;
        if (_collisionBot?.ActorId == actorId) _botExplosions++;
    }

    public override void _PhysicsProcess(double delta)
    {
        if (!_active || _aircraft == null || _visuals == null || _cameraRig == null)
        {
            return;
        }

        _tick++;

        // Phase 1 (Tick 18): Verify Raven X9 visual hierarchy, bounds, nose alignment, and capture Spawn screenshot
        if (_tick == 18)
        {
            _visuals.MeasureVisualHierarchy();
            Aabb bounds = _visuals.LocalVisualBounds;
            Vector3 forwardDir = (-_aircraft.GlobalBasis.Z).Normalized();
            Vector3 velDir = _aircraft.Velocity.Normalized();
            float noseAlignmentDot = forwardDir.Dot(velDir);

            GD.Print($"[AUTOTEST] Loaded meshes: {_visuals.LoadedMeshCount}, Visual AABB size: {bounds.Size}, Nose-Velocity dot: {noseAlignmentDot:F4}");
            Assert(_visuals.LoadedMeshCount >= 70, $"Expected Raven X9 meshes >= 70, got {_visuals.LoadedMeshCount}");
            Assert(bounds.Size.X > 7.5f && bounds.Size.X < 9.0f, $"Unexpected wingspan X: {bounds.Size.X}");
            Assert(bounds.Size.Z > 7.5f && bounds.Size.Z < 9.0f, $"Unexpected length Z: {bounds.Size.Z}");
            Assert(noseAlignmentDot > 0.995f, $"Aircraft nose (-Z) not aligned with velocity: dot={noseAlignmentDot}");

            if (!_capturedSpawnShot)
            {
                _capturedSpawnShot = true;
                SaveViewportScreenshot("docs/screenshots/flight_test_spawn.png");
            }

            // Pull up from low altitude + increase throttle
            _aircraft.ExternalInputSample = new FlightInputSample(
                ThrottleAxis: 1.0f,
                PitchInput: 0.55f,
                YawInput: -0.08f,
                ManualRollInput: 0.0f,
                BoostHeld: false);
        }

        // Phase 2 (Tick 52): Verify climb & throttle increase, then engage banked turn toward volcano + Boost
        if (_tick == 52)
        {
            GD.Print($"[AUTOTEST] After climb: Alt={_aircraft.State.AltitudeMeters:F1}m, Throttle={_aircraft.State.Throttle:F2}, Speed={_aircraft.State.CurrentSpeed:F1}m/s");
            Assert(_aircraft.State.AltitudeMeters > 33.0f, $"Expected climb above 33m from 24m offshore spawn, got {_aircraft.State.AltitudeMeters:F1}m");
            Assert(_aircraft.State.Throttle > 0.75f, $"Expected throttle increase, got {_aircraft.State.Throttle:F2}");

            _speedBeforeBoost = _aircraft.State.CurrentSpeed;
            _aircraft.ExternalInputSample = new FlightInputSample(
                ThrottleAxis: 1.0f,
                PitchInput: -0.18f,
                YawInput: 0.36f,
                ManualRollInput: 0.42f,
                BoostHeld: true);
        }

        // Phase 3 (Tick 92): Verify Boost speed, energy drain, camera tether & FOV expansion, capture Boost screenshot
        if (_tick == 92)
        {
            float distCamToPlane = _cameraRig.GlobalPosition.DistanceTo(_aircraft.GlobalPosition);
            GD.Print($"[AUTOTEST] During Boost+Turn: Speed={_aircraft.State.CurrentSpeed:F1}m/s, BoostEnergy={_aircraft.State.BoostEnergy:F1}, CamFOV={_cameraRig.CurrentFov:F1}, CamDist={distCamToPlane:F1}m");

            Assert(_aircraft.State.IsBoosting, "Expected aircraft to be actively boosting");
            Assert(_aircraft.State.CurrentSpeed > _speedBeforeBoost + 25.0f, "Expected significant speed gain during Boost");
            Assert(_aircraft.State.BoostEnergy < 95.0f, "Expected Boost energy to drain while boosting");
            Assert(_cameraRig.CurrentFov > _cameraRig.BaseFov + 2.5f, "Expected ChaseCamera FOV to widen during Boost");
            Assert(distCamToPlane > 9.0f && distCamToPlane < 16.5f, $"Expected ChaseCamera tethered cleanly behind aircraft, dist={distCamToPlane:F1}m");

            if (!_capturedBoostShot)
            {
                _capturedBoostShot = true;
                SaveViewportScreenshot("docs/screenshots/flight_test_boost_turn.png");
            }

            // Test window focus out/in safety
            _aircraft.Notification((int)Node.NotificationWMWindowFocusOut);
            _aircraft.Notification((int)Node.NotificationWMWindowFocusIn);
            Assert(_aircraft.MouseAimNormalized == Vector2.Zero, "Expected mouse aim offset cleared after focus transition");
        }

        // Phase 4 (Tick 102): Verify manual R reset
        if (_tick == 102)
        {
            _aircraft.ExternalInputSample = new FlightInputSample(0, 0, 0, 0, false);
            _aircraft.ResetToSpawn("AUTOTEST_MANUAL_RESET_R");

            float spawnError = _aircraft.GlobalPosition.DistanceTo(_aircraft.SpawnTransform.Origin);
            GD.Print($"[AUTOTEST] After R reset: SpawnPosError={spawnError:F4}m, BoostEnergy={_aircraft.State.BoostEnergy:F1}");
            Assert(spawnError < 0.01f, $"Expected exact reset to SpawnTransform, error={spawnError}");
            Assert(Mathf.IsEqualApprox(_aircraft.State.BoostEnergy, _aircraft.Config!.MaxBoostEnergy), "Expected full boost energy after reset");

            BuildCrashCases();
            BeginCrashCase();
            return;
        }

        if (_crashCases.Length > 0)
        {
            CheckCrashCase();
        }
    }

    private void BuildCrashCases()
    {
        StaticBody3D foliage = GetNode<StaticBody3D>("../ArchipelagoWorld/CoastalTreeColliders");
        CollisionShape3D canopy = foliage.GetChildren().OfType<CollisionShape3D>()
            .First(shape => shape.Shape is CylinderShape3D && shape.GlobalPosition.X < -20 && shape.GlobalPosition.Z > 35);
        Vector3 botPos = new(18.0f, 190.0f, 350.0f);
        _collisionBot = GetNode<TrainingDirector>("../TrainingDirector").SpawnBot(
            901, "CrashTestBot", botPos, botPos, allowAttack: false);
        _collisionBot?.SetPhysicsProcess(false);
        _crashCases = new[]
        {
            new CrashCase("water", new Vector3(0, 12, 375), new Vector3(0, -0.9f, -0.25f)),
            new CrashCase("hangar wall", new Vector3(10, 11, -130), Vector3.Right),
            new CrashCase("cliff", new Vector3(-29, 28, -220), Vector3.Left),
            new CrashCase("coastal tree", canopy.GlobalPosition + Vector3.Left * 13.0f, Vector3.Right),
            new CrashCase("aircraft-to-aircraft", botPos + Vector3.Left * 24.0f, Vector3.Right, HitsAircraft: true)
        };
    }

    private void BeginCrashCase()
    {
        CrashCase scenario = _crashCases[_caseIndex];
        _caseStartedAt = _tick;
        _deathsBeforeCrash = _aircraft!.CombatState.Deaths;
        _playerExplosions = 0;
        _botExplosions = 0;
        _observedDeath = false;
        _aircraft.GlobalTransform = new Transform3D(Basis.LookingAt(scenario.Direction.Normalized(), Vector3.Up), scenario.Start);
        _aircraft.ExternalInputSample = new FlightInputSample(0, 0, 0, 0, false);
    }

    private void CheckCrashCase()
    {
        CrashCase scenario = _crashCases[_caseIndex];
        int elapsed = _tick - _caseStartedAt;
        if (elapsed > 215)
        {
            Fail($"Timed out waiting for destruction and respawn after {scenario.Name} impact.");
            GetTree().Quit(1);
            return;
        }

        var aircraft = _aircraft!;
        if (!aircraft.CombatState.IsAlive && !_observedDeath)
        {
            _observedDeath = true;
            Assert(aircraft.CombatState.Deaths == _deathsBeforeCrash + 1, $"{scenario.Name}: expected exactly one death");
            Assert(_playerExplosions == 1 && !(_visuals!.Visible) && aircraft.CollisionLayer == 0,
                $"{scenario.Name}: expected one explosion, hidden model and disabled dead aircraft collision");
            if (scenario.HitsAircraft)
            {
                Assert(_collisionBot != null && !_collisionBot.CombatState.IsAlive && _collisionBot.CombatState.Deaths == 1
                    && _botExplosions == 1 && aircraft.CombatState.Kills == 0 && _collisionBot.CombatState.Kills == 0,
                    "Aircraft collision must destroy both pilots once without awarding a weapons kill");
            }
        }

        if (!_observedDeath || !aircraft.CombatState.IsAlive)
        {
            return;
        }

        Assert(aircraft.CollisionLayer != 0 && _visuals!.Visible && aircraft.CombatState.Health > 0.0f
            && aircraft.CombatState.Deaths == _deathsBeforeCrash + 1, $"{scenario.Name}: respawn failed to restore the aircraft");
        GD.Print($"[CRASH AUTOTEST] {scenario.Name}: death, explosion and respawn verified.");
        _caseIndex++;
        if (_caseIndex < _crashCases.Length)
        {
            BeginCrashCase();
            return;
        }

        GD.Print(_failed ? "[AUTOTEST SUMMARY] FAILED one or more checks." : "[AUTOTEST SUMMARY] ALL FLIGHT AND CRASH CHECKS PASSED.");
        GetTree().Quit(_failed ? 1 : 0);
    }

    private void SaveViewportScreenshot(string relativePath)
    {
        if (DisplayServer.GetName() == "headless")
        {
            GD.Print($"[AUTOTEST] Skipping screenshot '{relativePath}' in headless display mode.");
            return;
        }

        Image? img = GetViewport()?.GetTexture()?.GetImage();
        if (img == null || img.IsEmpty())
        {
            GD.PrintErr($"[AUTOTEST] Could not capture viewport image for '{relativePath}'.");
            return;
        }

        string absPath = ProjectSettings.GlobalizePath($"res://{relativePath}");
        string? dir = Path.GetDirectoryName(absPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        Error err = img.SavePng(absPath);
        GD.Print($"[AUTOTEST] Saved screenshot '{absPath}' (result={err}, size={img.GetWidth()}x{img.GetHeight()}).");
    }

    private void Assert(bool condition, string message)
    {
        if (!condition)
        {
            Fail(message);
        }
    }

    private void Fail(string message)
    {
        _failed = true;
        GD.PrintErr($"[AUTOTEST FAIL] {message}");
    }
}
