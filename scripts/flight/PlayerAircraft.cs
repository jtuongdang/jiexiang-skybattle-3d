using Godot;
using SkyBattle3D.Camera;
using SkyBattle3D.Combat;
using SkyBattle3D.Network;
using SkyBattle3D.Settings;
using SkyBattle3D.Mobile;
using SkyBattle3D.Modes;

namespace SkyBattle3D.Flight;

/// <summary>
/// Playable Falcon X aircraft controller (CharacterBody3D) implementing ICombatActor.
/// Handles mouse + keyboard input sampling, strict cursor-recapture click guard (recapture click never fires gun),
/// fixed-timestep simulation, terrain/sea collision detection, combat death/respawn, and weapon triggers.
/// </summary>
public partial class PlayerAircraft : CharacterBody3D, ICombatActor
{
    [Signal]
    public delegate void RespawnedEventHandler(string reason);

    [ExportGroup("Configuration")]
    [Export] public FlightConfig? Config { get; set; }

    [ExportGroup("Quick Control Overrides")]
    [Export(PropertyHint.Range, "0.1,3.0,0.05")] public float MouseSensitivityMultiplier { get; set; } = 1.0f;
    [Export] public bool InvertVerticalAxis { get; set; } = false;
    [Export] public bool CaptureMouseOnStart { get; set; } = true;

    // ICombatActor implementation (mutable for Online team/slot assignment)
    public int ActorId { get; private set; } = 1;
    public int TeamId { get; private set; } = 1;
    public AircraftClassId SelectedClassId { get; private set; } = AircraftClassId.FalconX;
    public string OnlineCallsign { get; private set; } = string.Empty;
    public string DisplayName => !string.IsNullOrEmpty(OnlineCallsign) ? OnlineCallsign : (Config?.DisplayName ?? "Falcon X");
    public Vector3 CombatPosition => GlobalPosition;
    public Vector3 CombatVelocity => Velocity;
    public Basis CombatBasis => GlobalBasis;
    public CombatantState CombatState { get; } = new();

    public FlightState State { get; } = new();
    public Transform3D SpawnTransform { get; private set; }
    public System.Func<PlayerAircraft, Transform3D>? CustomRespawnLocator { get; set; }
    public Vector2 MouseAimNormalized => _mouseAimOffset;
    public int RespawnCount { get; private set; }
    public string LastStatusMessage { get; private set; } = string.Empty;
    public bool ExternalInputOverrideActive { get; set; }
    public FlightInputSample ExternalInputSample { get; set; }
    public bool CombatControlsEnabled { get; set; } = true;
    private bool _gameplayOverlayBlockingInput;
    internal bool WorldMapBlockingInput { get; set; }
    public bool GameplayOverlayBlockingInput
    {
        get => _gameplayOverlayBlockingInput || WorldMapBlockingInput;
        set => _gameplayOverlayBlockingInput = value;
    }
    public bool OnlineNetworkControlled { get; set; }
    public MobileFlightInput TouchInput { get; } = new();

    private AircraftVisuals? _visuals;
    private MobileFlightDetail? _mobileDetail;
    private CombatSimulation? _combatSim;
    private LaserWeapon? _laser;
    internal TrainingLaserSpec? TrainingLaser { get; private set; }
    internal Vector3 GetLaserVisualMuzzle(Vector3 offset) => _visuals?.ToModelPivotGlobal(offset) ?? ToGlobal(offset);
    private int _offlineHeavyRequest;
    internal LaserFirePhase LaserState => _laser?.State ?? LaserFirePhase.Idle;
    private uint _liveCollisionLayer;
    private Vector2 _mouseAimOffset = Vector2.Zero;
    private float _mouseIdleTimer;
    private bool _hasWindowFocus = true;
    private int _ignoreMouseFramesAfterFocus;
    private bool _suppressFireUntilLeftButtonRelease;

    public override void _Ready()
    {
        EnsureDefaultInputMap();
        UserSettings.EnsureLoaded();

        Config ??= new FlightConfig();
        ApplySharedUserSettings();
        UserSettings.Changed += ApplySharedUserSettings;

        _liveCollisionLayer = CollisionLayer;
        SpawnTransform = GlobalTransform;
        _visuals = GetNodeOrNull<AircraftVisuals>("VisualRoot");
        _combatSim = GetNodeOrNull<CombatSimulation>("../CombatSimulation");
        if (_combatSim != null) _combatSim.ArenaCleared += ResetLaserWeapon;
        ApplyAircraftClass(UserSettings.SelectedAircraft);
        _combatSim?.RegisterActor(this, clearStats: true);

        State.Reset(Config!, SpawnTransform.Basis, SpawnTransform.Origin.Y);
        Velocity = State.Velocity;

        if (CaptureMouseOnStart && !MobilePlatform.IsPlaytest && !GameplayOverlayBlockingInput && DisplayServer.GetName() != "headless")
        {
            Input.MouseMode = Input.MouseModeEnum.Captured;
        }
    }

    public void ApplyAircraftClass(AircraftClassId classId)
    {
        var spec = classId == AircraftClassId.Colossus ? LaunchContext.OfflineWarshipSpec : null;
        ApplyAircraftSpec(spec ?? AircraftCatalog.Get(classId), preserveKinematics: false);
    }

    internal void SetCosmeticAppearance(AircraftClassId classId)
    {
        if (_visuals is { } visuals && visuals.CurrentClassId != classId)
            visuals.SetAircraftClass(classId);
    }

    public void ApplyAircraftSpec(AircraftClassSpec spec, bool preserveKinematics = false)
    {
        if (!preserveKinematics || spec.ClassId != AircraftClassId.FalconX) CancelHover();
        SetTrainingLaser(spec.TrainingLaser);
        bool wasFlagship = SelectedClassId == AircraftClassId.Titanclaw;
        bool wasOverlord = SelectedClassId == AircraftClassId.RavagerReaperOverlord;
        CollisionMask = spec.ClassId == AircraftClassId.Colossus ? 9u : CombatSimulation.FlightCollisionMask;
        SelectedClassId = spec.ClassId;
        bool flagship = spec.ClassId == AircraftClassId.Titanclaw;
        bool overlord = spec.ClassId == AircraftClassId.RavagerReaperOverlord;
        if (wasOverlord && !overlord)
        {
            foreach (Node child in GetChildren())
                if (child.Name.ToString().StartsWith("Overlord")) { RemoveChild(child); child.QueueFree(); }
        }
        if (GetNodeOrNull("CarrierHull") != null && spec.ClassId != AircraftClassId.Colossus)
        {
            foreach (Node child in GetChildren())
                if (child.Name.ToString().StartsWith("Carrier")) { RemoveChild(child); child.QueueFree(); }
        }
        if (spec.ClassId == AircraftClassId.Colossus)
        {
            if (GetNodeOrNull("CarrierHull") == null) CarrierDefinition.AddCollision(this);
            GetNode<CollisionShape3D>("FuselageCollision").Disabled = true;
            GetNode<CollisionShape3D>("WingsCollision").Disabled = true;
        }
        else if (wasFlagship != flagship || overlord || GetNode<CollisionShape3D>("FuselageCollision").Disabled)
        {
            ApplyFlagshipCollision(flagship);
            if (overlord)
            {
                GetNode<CollisionShape3D>("FuselageCollision").Disabled = true;
                GetNode<CollisionShape3D>("WingsCollision").Disabled = true;
                if (GetNodeOrNull("OverlordHull") == null) TitanclawDefinition.AddOverlordCollisionShapes(this);
            }
        }
        ConfigureCoastCollision();
        Config = spec.BuildFlightConfig(InvertVerticalAxis);
        float invuln = _combatSim?.Config.SpawnInvulnerabilitySeconds ?? 1.8f;
        CombatState.ApplyAircraftSpec(spec, invuln, clearStats: false);
        if (_visuals is { } visuals && visuals.CurrentClassId != spec.ClassId)
        {
            _mobileDetail?.Clear();
            visuals.SetAircraftClass(spec.ClassId);
        }
        if (MobilePlatform.IsPlaytest && _visuals!=null)
        {
            if(_mobileDetail==null)
            {
                _mobileDetail=new MobileFlightDetail { Name="MobileFlightDetail" };
                AddChild(_mobileDetail);
            }
            _mobileDetail.Configure(_visuals,spec);
        }
        _visuals?.ApplyHeavyTuning(spec.TrainingLaser?.Heavy);
        if (!preserveKinematics)
        {
            State.Reset(Config, GlobalTransform.Basis, GlobalPosition.Y);
            Velocity = State.Velocity;
        }
    }

    internal void SetTrainingLaser(TrainingLaserSpec? trainingLaser)
    {
        _laser?.ResetWeapon();
        TrainingLaser = trainingLaser;
        _visuals?.ApplyHeavyTuning(trainingLaser?.Heavy);
        if (trainingLaser is { } laserSpec && GetNodeOrNull<Marker3D>("LaserHardpoint") is { } hardpoint)
        {
            hardpoint.Position = laserSpec.MuzzleOffset;
            _laser?.ApplySpec(laserSpec);
        }
    }

    private void ApplyFlagshipCollision(bool enabled)
    {
        GetNode<CollisionShape3D>("FuselageCollision").Disabled = enabled;
        GetNode<CollisionShape3D>("WingsCollision").Disabled = enabled;
        if (enabled)
        {
            TitanclawDefinition.AddCollisionShapes(this);
            return;
        }

        foreach (Node child in GetChildren())
        {
            if (child is CollisionShape3D && child.Name.ToString().StartsWith("Titanclaw", System.StringComparison.Ordinal))
            {
                RemoveChild(child);
                child.QueueFree();
            }
        }
    }

    public override void _ExitTree()
    {
        UserSettings.Changed -= ApplySharedUserSettings;
        if (_combatSim != null) _combatSim.ArenaCleared -= ResetLaserWeapon;
    }

    private void ApplySharedUserSettings()
    {
        MouseSensitivityMultiplier = UserSettings.MouseSensitivity;
        InvertVerticalAxis = UserSettings.InvertPitch;
        if (Config != null)
        {
            Config.InvertPitch = InvertVerticalAxis;
        }
        if (IsInsideTree() && _visuals != null && SelectedClassId != UserSettings.SelectedAircraft && !OnlineNetworkControlled)
        {
            ApplyAircraftClass(UserSettings.SelectedAircraft);
        }
    }

    public void BindCombatSimulation(CombatSimulation sim)
    {
        if (_combatSim != null) _combatSim.ArenaCleared -= ResetLaserWeapon;
        _combatSim = sim;
        _combatSim.ArenaCleared += ResetLaserWeapon;
        if (_laser != null) _laser.BindToAircraft(this, sim);
        _combatSim.RegisterActor(this, clearStats: true);
    }

    public void SetNetworkIdentity(int actorId, int teamId, string callsign)
    {
        if (_combatSim != null && ActorId != actorId)
        {
            _combatSim.UnregisterActor(ActorId);
        }
        ActorId = actorId;
        TeamId = teamId;
        OnlineCallsign = callsign;
        _combatSim?.RegisterActor(this, clearStats: true);
    }

    public void RestoreOfflineIdentity()
    {
        if (OnlineNetworkControlled) SetCosmeticAppearance(SelectedClassId);
        if (_combatSim != null && ActorId != 1)
        {
            _combatSim.UnregisterActor(ActorId);
        }
        ActorId = 1;
        TeamId = 1;
        OnlineCallsign = string.Empty;
        OnlineNetworkControlled = false;
        CustomRespawnLocator = null;
        CombatState.AllowAutoRespawn = true;
        _combatSim?.RegisterActor(this, clearStats: true);
        int request = ++_offlineHeavyRequest;
        if (HeavyAircraftTuning.DefaultFor((int)SelectedClassId) != null)
        {
            SetTrainingLaser(AircraftCatalog.Get(SelectedClassId).TrainingLaser);
            _ = LoadOfflineHeavyAsync(SelectedClassId, request);
        }
    }

    private async System.Threading.Tasks.Task LoadOfflineHeavyAsync(AircraftClassId classId, int request)
    {
        AircraftConfigSnapshot? snapshot = await BackendEconomyClient.FetchPublishedConfigAsync(2500);
        if (snapshot == null || !IsInsideTree() || OnlineNetworkControlled || request != _offlineHeavyRequest ||
            SelectedClassId != classId || CombatState.ShotsFired != 0) return;
        SetTrainingLaser(snapshot.Get(classId).TrainingLaser);
    }

    public FlightInputSample SampleCurrentFlightInput(float dt)
    {
        return ExternalInputOverrideActive ? ExternalInputSample : SamplePlayerInput(dt);
    }

    public bool IsFireGunHeld =>
        !ExternalInputOverrideActive &&
        !GameplayOverlayBlockingInput &&
        State.Departure == null &&
        CombatControlsEnabled &&
        _hasWindowFocus &&
        (TouchInput.Enabled ? TouchInput.Primary :
            Input.MouseMode == Input.MouseModeEnum.Captured && !_suppressFireUntilLeftButtonRelease &&
            Input.IsMouseButtonPressed(MouseButton.Left));

    public void SetVisualAliveState(bool alive)
    {
        if (_visuals != null) _visuals.Visible = alive;
    }

    public void UpdateThrusterVisualsOnly(float dt)
    {
        if (Config == null) return;
        float normRoll = State.SmoothedRollRateRad / Mathf.Max(0.1f, Mathf.DegToRad(Config.RollSpeedDeg));
        float normPitch = State.SmoothedPitchRateRad / Mathf.Max(0.1f, Mathf.DegToRad(Config.PitchSpeedDeg));
        UpdateAircraftEffects();
        _visuals?.UpdateVisualState(State.Throttle, State.IsBoosting || State.IsHyperDashActive, normRoll, normPitch, dt);
    }

    public override void _Notification(int what)
    {
        if (what == NotificationWMWindowFocusOut || what == NotificationApplicationFocusOut)
        {
            _hasWindowFocus = false;
            TouchInput.Reset();
            _mouseAimOffset = Vector2.Zero;
            _suppressFireUntilLeftButtonRelease = false;
            if (Input.MouseMode == Input.MouseModeEnum.Captured)
            {
                Input.MouseMode = Input.MouseModeEnum.Visible;
            }
        }
        else if (what == NotificationWMWindowFocusIn || what == NotificationApplicationFocusIn)
        {
            _hasWindowFocus = true;
            _mouseAimOffset = Vector2.Zero;
            _ignoreMouseFramesAfterFocus = 2;
        }
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (TouchInput.Enabled) return;
        if (Config == null || ExternalInputOverrideActive || GameplayOverlayBlockingInput || OnlineNetworkControlled || State.Departure.HasValue)
        {
            // When OnlineNetworkControlled is true, still process mouse motion & recapture click below,
            // while OnlineClientController handles R / Q / Missile triggers into sequenced network packets!
            if (!OnlineNetworkControlled || Config == null || GameplayOverlayBlockingInput)
            {
                return;
            }
        }

        if (HandleHoverInput(@event))
        {
            GetViewport()?.SetInputAsHandled();
            return;
        }

        if (!OnlineNetworkControlled && CombatState.Titanclaw != null &&
            @event is InputEventKey { Pressed: true, Echo: false } flagshipKey)
        {
            Key key = flagshipKey.PhysicalKeycode == Key.None ? flagshipKey.Keycode : flagshipKey.PhysicalKeycode;
            TitanclawAbility? ability = key switch
            {
                Key.Q => TitanclawAbility.Dominion,
                Key.F => TitanclawAbility.Crown,
                Key.R => TitanclawAbility.Singularity,
                _ => null
            };
            if (ability is { } request)
            {
                TryActivateReactorAbility(request);
                return;
            }
        }

        if (!OnlineNetworkControlled && CombatState.Titanclaw == null && @event.IsActionPressed("reset_flight"))
        {
            if (CombatState.IsAlive)
            {
                ResetToSpawn("POSITION RESET (R)");
            }
            return;
        }

        if (@event.IsActionPressed("invert_pitch_toggle"))
        {
            InvertVerticalAxis = !InvertVerticalAxis;
            Config.InvertPitch = InvertVerticalAxis;
            UserSettings.SetInvertPitch(InvertVerticalAxis, save: true);
            LastStatusMessage = InvertVerticalAxis
                ? "INVERT PITCH ON"
                : "INVERT PITCH OFF";
            return;
        }

        if (!OnlineNetworkControlled && CombatState.Titanclaw == null &&
            @event.IsActionPressed("shield_ability") && CombatControlsEnabled && _combatSim != null)
        {
            if (_combatSim.TryActivateAbility(ActorId))
            {
                AircraftClassSpec spec = AircraftCatalog.Get(SelectedClassId);
                LastStatusMessage = $"ACTIVATED {spec.AbilityName.ToUpperInvariant()} (Q)";
            }
            return;
        }

        if (!OnlineNetworkControlled && @event.IsActionPressed("fire_missile") && CombatControlsEnabled && _combatSim != null)
        {
            if (Input.MouseMode == Input.MouseModeEnum.Captured || DisplayServer.GetName() == "headless")
            {
                _combatSim.TryFireMissile(ActorId);
            }
            return;
        }

        if (@event is InputEventMouseButton mouseButton)
        {
            if (mouseButton.ButtonIndex == MouseButton.Left && !mouseButton.Pressed)
            {
                _suppressFireUntilLeftButtonRelease = false;
                return;
            }

            // Strictly recapture cursor ONLY on left-click when cursor is unlocked — never fire on that click!
            if (mouseButton.Pressed
                && mouseButton.ButtonIndex == MouseButton.Left
                && Input.MouseMode != Input.MouseModeEnum.Captured
                && DisplayServer.GetName() != "headless")
            {
                Input.MouseMode = Input.MouseModeEnum.Captured;
                _ignoreMouseFramesAfterFocus = 2;
                _suppressFireUntilLeftButtonRelease = true;
                GetViewport()?.SetInputAsHandled();
                return;
            }
        }

        if (@event is InputEventMouseMotion motion
            && _hasWindowFocus
            && Input.MouseMode == Input.MouseModeEnum.Captured)
        {
            if (_ignoreMouseFramesAfterFocus > 0)
            {
                _ignoreMouseFramesAfterFocus--;
                return;
            }

            if (IsHovering)
            {
                AddHoverLook(motion.ScreenRelative);
                GetViewport()?.SetInputAsHandled();
                return;
            }

            float sensitivity = Mathf.Max(0.05f, Config.MouseSensitivity * MouseSensitivityMultiplier);
            float radius = Mathf.Max(40.0f, Config.MouseVirtualRadiusPx);
            Vector2 deltaNorm = (motion.Relative * sensitivity) / radius;
            _mouseAimOffset += deltaNorm;
            if (_mouseAimOffset.Length() > 1.0f)
            {
                _mouseAimOffset = _mouseAimOffset.Normalized();
            }

            _mouseIdleTimer = 0.0f;
        }
    }

    public override void _PhysicsProcess(double delta)
    {
        if (Hover != HoverPhase.Off && !CanHover) CancelHover();
        // In Online mode, OnlineClientController drives prediction & reconciliation directly
        if (Config == null || !CombatState.IsAlive || OnlineNetworkControlled)
        {
            return;
        }

        float dt = (float)delta;
        if (State.Departure is { } departure)
        {
            departure.Step(this, State, Config, dt);
            _combatSim?.ResolveFlightCollision(this, hitWater: false);
            UpdateThrusterVisualsOnly(dt);
            return;
        }
        if (_ignoreMouseFramesAfterFocus > 0 && Input.MouseMode == Input.MouseModeEnum.Captured)
        {
            _ignoreMouseFramesAfterFocus--;
        }

        if (CombatState.PendingHyperDashBoostGrant)
        {
            CombatState.PendingHyperDashBoostGrant = false;
            State.BoostEnergy = Mathf.Min(Config.MaxBoostEnergy, State.BoostEnergy + 35.0f);
        }
        State.IsHyperDashActive = CombatState.IsHyperDashing;

        FlightInputSample sample = ExternalInputOverrideActive
            ? ExternalInputSample
            : SamplePlayerInput(dt);
        bool coastCollision = UsesCoastCollision;
        Basis previousOrientation = coastCollision ? GlobalBasis : Basis.Identity;

        if (IsHovering)
            StepHover(sample, Config, dt);
        else if (Hover == HoverPhase.Accelerating)
            StepHoverAcceleration(sample, Config, dt);
        else
            GlobalBasis = FlightSimulation.Step(GlobalBasis, GlobalPosition.Y, sample, Config, State, dt);

        Velocity = State.Velocity;
        bool collided = MoveAndSlide();
        State.AltitudeMeters = GlobalPosition.Y - Config.SeaLevelY;
        bool hitWater = GlobalPosition.Y <= Config.SeaLevelY + Config.WaterCrashMargin;
        bool destroyed;
        if (coastCollision)
        {
            _coastScrapeCooldown = Mathf.Max(0f, _coastScrapeCooldown - dt);
            destroyed = ResolveCoastFlightCollision(State.Velocity, previousOrientation, dt, hitWater);
        }
        else
        {
            destroyed = _combatSim?.ResolveFlightCollision(this, hitWater) == true;
        }
        if (destroyed)
        {
            return;
        }

        if (_combatSim == null && (collided || hitWater))
        {
            ResetToSpawn("COLLISION · POSITION RESET");
            return;
        }

        bool triggerHeld = IsFireGunHeld;
        if (TouchInput.Enabled)
        {
            bool missile = TouchInput.ConsumeMissile();
            bool ability = TouchInput.ConsumeAbility();
            if (!GameplayOverlayBlockingInput && CombatControlsEnabled && _hasWindowFocus && CombatState.IsAlive)
            {
                if (missile) _combatSim?.TryFireMissile(ActorId);
                if (ability)
                {
                    if (CombatState.Titanclaw != null) TryActivateReactorAbility(TitanclawAbility.Dominion);
                    else _combatSim?.TryActivateAbility(ActorId);
                }
            }
        }

        float normRoll = State.SmoothedRollRateRad / Mathf.Max(0.1f, Mathf.DegToRad(Config.RollSpeedDeg));
        float normPitch = State.SmoothedPitchRateRad / Mathf.Max(0.1f, Mathf.DegToRad(Config.PitchSpeedDeg));
        UpdateAircraftEffects();
        _visuals?.UpdateVisualState(State.Throttle, State.IsBoosting || State.IsHyperDashActive, normRoll, normPitch, dt);
        if (!ExternalInputOverrideActive) StepPrimaryWeapon(triggerHeld, dt);
    }

    internal void TryActivateReactorAbility(TitanclawAbility ability)
    {
        if (!OnlineNetworkControlled && CombatControlsEnabled && !GameplayOverlayBlockingInput
            && _combatSim?.TryActivateTitanclaw(ActorId, State, ability) == true)
            LastStatusMessage = $"OMEGA REACTOR · {ability.ToString().ToUpperInvariant()}";
    }

    internal void StepPrimaryWeapon(bool held, float dt)
    {
        if (_combatSim?.CanUseTrainingLaser(this) != true || TrainingLaser is not { } laserSpec)
        {
            ResetLaserWeapon();
            if (held) _combatSim?.TryFireGun(ActorId);
            return;
        }

        if (!_combatSim.WeaponsEnabled || !CombatState.IsAlive)
        {
            ResetLaserWeapon();
            return;
        }

        if (_laser == null)
        {
            if (!held) return;
            var hardpoint = GetNode<Marker3D>("LaserHardpoint");
            _laser = GD.Load<PackedScene>("res://scenes/combat/LaserBeam.tscn").Instantiate<LaserWeapon>();
            hardpoint.AddChild(_laser);
            _laser.BindToAircraft(this, _combatSim);
            _laser.ApplySpec(laserSpec);
            if (GetNodeOrNull<ChaseCamera>("../ChaseCameraRig") is { } camera)
                _laser.CameraShakeRequested += camera.AddShakeTrauma;
        }
        // Keep the emitter at the rendered nose through visual banking. Aim remains on the flight axis.
        var mount = (Node3D)_laser.GetParent();
        _laser.GlobalPosition = GetLaserVisualMuzzle(mount.Position);
        _laser.StepTrigger(held, dt);
    }

    private void ResetLaserWeapon()
    {
        if (_laser is { State: not LaserFirePhase.Idle } laser) laser.ResetWeapon();
    }

    public void OnCombatDestroyed()
    {
        CancelHover();
        ResetLaserWeapon();
        State.Departure = null;
        if (_visuals != null)
        {
            _visuals.Visible = false;
        }
        CollisionLayer = 0;
        Velocity = Vector3.Zero;
        LastStatusMessage = "AIRCRAFT DESTROYED · RESPAWNING...";
    }

    public void OnCombatRespawned()
    {
        if (CustomRespawnLocator != null)
        {
            SpawnTransform = CustomRespawnLocator(this);
        }
        if (_visuals != null)
        {
            _visuals.Visible = true;
        }
        CollisionLayer = _liveCollisionLayer;
        ResetToSpawn("RESPAWNED · HEALTH AND SHIELD RESTORED");
    }

    public void SetSpawnTransform(Transform3D spawnTransform)
    {
        SpawnTransform = spawnTransform;
    }

    internal void BeginRunwayDeparture(RunwayDeparture departure)
    {
        if (Config == null) return;
        departure.Begin(this, State, Config, CombatState);
        EmitSignal(SignalName.Respawned, $"DEPARTURE · AIRFIELD {departure.AirfieldName.ToUpperInvariant()}");
    }

    public void ShowStatusMessage(string message)
    {
        LastStatusMessage = message;
    }

    public void SuppressNextClickFire()
    {
        _suppressFireUntilLeftButtonRelease = Input.IsMouseButtonPressed(MouseButton.Left);
    }

    public void ResetToSpawn(string reason)
    {
        CancelHover();
        _coastScrapeCooldown = 0f;
        ResetLaserWeapon();
        if (Config == null)
        {
            return;
        }

        GlobalTransform = SpawnTransform;
        _mouseAimOffset = Vector2.Zero;
        _mouseIdleTimer = 0.0f;
        State.Reset(Config, SpawnTransform.Basis, SpawnTransform.Origin.Y);
        Velocity = State.Velocity;
        if (_visuals != null)
        {
            _visuals.Visible = true;
        }
        if (_combatSim != null && CombatState.IsAlive)
        {
            CombatState.Health = CombatState.MaxHealth;
            CombatState.Shield = CombatState.MaxShield;
        }
        RespawnCount++;
        LastStatusMessage = reason;
        UpdateAircraftEffects();
        _visuals?.UpdateVisualState(State.Throttle, false, 0.0f, 0.0f, 0.1f);
        EmitSignal(SignalName.Respawned, reason);
    }

    private void UpdateAircraftEffects()
    {
        if (_visuals == null) return;
        _visuals.AbilityActive = CombatState.AbilityActiveTimer > 0.0f || CombatState.IsShieldOvercharged;
        _visuals.TitanclawReactor = CombatState.Titanclaw?.Timers ?? default;
        _visuals.HullIntegrity = CombatState.Health / Mathf.Max(1f, CombatState.MaxHealth);
    }

    private FlightInputSample SamplePlayerInput(float dt)
    {
        if (!_hasWindowFocus || GameplayOverlayBlockingInput)
        {
            return new FlightInputSample(0.0f, 0.0f, 0.0f, 0.0f, false);
        }

        if (TouchInput.Enabled)
        {
            _mouseAimOffset = TouchInput.Aim;
            return TouchInput.Sample(InvertVerticalAxis);
        }
        Config!.InvertPitch = InvertVerticalAxis;

        _mouseIdleTimer += dt;
        if (_mouseIdleTimer > 0.04f && Config.MouseReturnToCenterRate > 0.0f)
        {
            _mouseAimOffset = _mouseAimOffset.MoveToward(
                Vector2.Zero,
                Config.MouseReturnToCenterRate * dt);
        }

        Vector2 aim = ApplyDeadzone(_mouseAimOffset, Config.MouseDeadzone);

        float pitchSign = Config.InvertPitch ? 1.0f : -1.0f;
        float pitch = aim.Y * pitchSign;
        float yaw = aim.X;

        if (Input.IsKeyPressed(Key.Up))
        {
            pitch = Mathf.Clamp(pitch + (Config.InvertPitch ? -1.0f : 1.0f), -1.0f, 1.0f);
        }
        if (Input.IsKeyPressed(Key.Down))
        {
            pitch = Mathf.Clamp(pitch + (Config.InvertPitch ? 1.0f : -1.0f), -1.0f, 1.0f);
        }
        if (Input.IsKeyPressed(Key.Left))
        {
            yaw = Mathf.Clamp(yaw - 0.85f, -1.0f, 1.0f);
        }
        if (Input.IsKeyPressed(Key.Right))
        {
            yaw = Mathf.Clamp(yaw + 0.85f, -1.0f, 1.0f);
        }

        float throttleAxis = Input.GetAxis("throttle_down", "throttle_up");
        float rollAxis = Input.GetAxis("roll_left", "roll_right");
        bool boostHeld = Input.IsActionPressed("boost");

        return new FlightInputSample(throttleAxis, pitch, yaw, rollAxis, boostHeld);
    }

    private static Vector2 ApplyDeadzone(Vector2 raw, float deadzone)
    {
        float len = raw.Length();
        if (len <= deadzone || len <= 0.0001f)
        {
            return Vector2.Zero;
        }

        float rescaled = Mathf.Clamp((len - deadzone) / Mathf.Max(0.01f, 1.0f - deadzone), 0.0f, 1.0f);
        return raw / len * rescaled;
    }

    private static void EnsureDefaultInputMap()
    {
        EnsureKeyAction("throttle_up", Key.W);
        EnsureKeyAction("throttle_down", Key.S);
        EnsureKeyAction("roll_left", Key.A);
        EnsureKeyAction("roll_right", Key.D);
        EnsureKeyAction("boost", Key.Shift);
        EnsureKeyAction("flight_hover", Key.H);
        EnsureKeyAction("reset_flight", Key.R);
        EnsureKeyAction("invert_pitch_toggle", Key.I);
        EnsureKeyAction("toggle_cursor", Key.Escape);
        EnsureKeyAction("shield_ability", Key.Q);

        if (!InputMap.HasAction("fire_missile"))
        {
            InputMap.AddAction("fire_missile");
            InputMap.ActionAddEvent("fire_missile", new InputEventMouseButton { ButtonIndex = MouseButton.Right });
            InputMap.ActionAddEvent("fire_missile", new InputEventKey { PhysicalKeycode = Key.E });
            InputMap.ActionAddEvent("fire_missile", new InputEventKey { PhysicalKeycode = Key.Key2 });
        }
    }

    private static void EnsureKeyAction(string actionName, Key physicalKey)
    {
        if (InputMap.HasAction(actionName))
        {
            return;
        }

        InputMap.AddAction(actionName);
        InputMap.ActionAddEvent(actionName, new InputEventKey { PhysicalKeycode = physicalKey });
    }
}
