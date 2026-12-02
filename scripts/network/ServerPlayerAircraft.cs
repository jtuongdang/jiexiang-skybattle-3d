using Godot;
using SkyBattle3D.Combat;
using SkyBattle3D.Domination;
using SkyBattle3D.Flight;

namespace SkyBattle3D.Network;

/// <summary>
/// Server-authoritative player aircraft physics body (CharacterBody3D, zero meshes/VFX/camera).
/// Runs the exact same FlightSimulation, terrain collision, and CombatSimulation rules as offline Falcon X.
/// </summary>
public partial class ServerPlayerAircraft : CharacterBody3D, ICombatActor
{
    public int ActorId { get; private set; }
    public int TeamId { get; private set; }
    public int SlotIndex { get; private set; }
    public string DisplayName { get; set; } = "Pilot";
    public string SessionToken { get; set; } = string.Empty;
    public string PlayerAccountToken { get; set; } = string.Empty;
    public string? VerifiedPlayerId { get; set; }
    public AircraftClassId ApprovedClassId { get; private set; } = AircraftClassId.FalconX;

    public Vector3 CombatPosition => GlobalPosition;
    public Vector3 CombatVelocity => Velocity;
    public Basis CombatBasis => GlobalBasis;
    public CombatantState CombatState { get; } = new();

    public FlightConfig Config { get; private set; } = new();
    public FlightState Flight { get; } = new();
    public Transform3D SpawnTransform { get; private set; }
    public System.Func<ServerPlayerAircraft, Transform3D>? CustomSpawnLocator { get; set; }
    public System.Func<Vector3, bool>? IsPositionWeaponsSuppressed { get; set; }
    public bool AllowManualReset { get; set; } = true;
    internal bool CarrierBoarding { get; set; }
    internal System.Func<ServerPlayerAircraft, float, InputButtons, bool>? CarrierFlightStep { get; set; }
    public bool SupportsOnlineLaser { get; init; }
    internal TrainingLaserSpec? OnlineLaserSpec { get; private set; }
    internal LaserBeamSample? OnlineLaserSample { get; private set; }
    internal byte SurvivalLevel { get; private set; }

    public uint LastAcceptedInputSeq { get; private set; }
    public int RejectedStaleOrInvalidPackets { get; private set; }

    private CombatSimulation? _combatSim;

    private FlightInputSample _latestSample;
    private InputButtons _latestButtons;
    private InputButtons _previousButtons;
    private float _timeSinceInput = float.PositiveInfinity;
    private HoverMotionState _hoverState;
    private readonly LaserFireCycle _laserCycle = new();
    private readonly HeavyLaserCycle _heavyLaserCycle = new();
    private RayCast3D? _laserRay;
    private bool _laserHitCounted;

    public void Initialize(CombatSimulation combatSim, int slotIndex, int actorId, int teamId, string callsign, string sessionToken,
        AircraftClassId classId = AircraftClassId.FalconX, Transform3D? initialSpawn = null)
    {
        _combatSim = combatSim;
        SlotIndex = slotIndex;
        ActorId = actorId;
        TeamId = teamId;
        DisplayName = callsign;
        SessionToken = sessionToken;

        CollisionLayer = teamId == DominationSimulation.TeamBlue ? 2u : 4u;
        CollisionMask = CombatSimulation.FlightCollisionMask;
        MotionMode = MotionModeEnum.Floating;

        if (classId == AircraftClassId.Colossus)
        {
            CarrierDefinition.AddCollision(this);
            AllowManualReset = false;
        }
        else if (classId == AircraftClassId.Titanclaw)
        {
            AircraftClassSpec spec = AircraftCatalog.Get(classId);
            Config = spec.BuildFlightConfig();
            CombatState.AircraftClass = classId;
            TitanclawDefinition.AddCollisionShapes(this);
            AllowManualReset = false;
        }
        else if (classId == AircraftClassId.RavagerReaperOverlord)
        {
            TitanclawDefinition.AddOverlordCollisionShapes(this);
        }
        else
        {
            AddChild(new CollisionShape3D
            {
                Position = new Vector3(0, 0.28f, -0.35f), Shape = new BoxShape3D { Size = new Vector3(2.1f, 1.55f, 7.6f) }
            });
            AddChild(new CollisionShape3D
            {
                Position = new Vector3(0, 0.06f, 0.25f), Shape = new BoxShape3D { Size = new Vector3(7.8f, 0.55f, 2.9f) }
            });
        }

        SpawnTransform = initialSpawn ?? (CustomSpawnLocator != null
            ? CustomSpawnLocator(this)
            : DominationSimulation.GetTeamSlotSpawn(teamId, slotIndex % 4));
        GlobalTransform = SpawnTransform;
        Flight.Reset(Config, SpawnTransform.Basis, SpawnTransform.Origin.Y);
        Velocity = Flight.Velocity;

        _combatSim.RegisterActor(this, clearStats: true);
    }

    public void ApplyAircraftSpec(AircraftClassSpec spec)
    {
        ConfigureAircraftSpec(spec);
        float invuln = _combatSim?.Config.SpawnInvulnerabilitySeconds ?? 1.8f;
        CombatState.ApplyAircraftSpec(spec, invuln, clearStats: false);
        Flight.Reset(Config, GlobalTransform.Basis, GlobalPosition.Y);
        Velocity = Flight.Velocity;
    }

    internal void SetSurvivalLevel(byte level)
    {
        float previousMaxHealth = CombatState.MaxHealth;
        float previousMaxShield = CombatState.MaxShield;
        bool levelUp = SurvivalLevel > 0 && level > SurvivalLevel && CombatState.IsAlive;
        SurvivalLevel = level;
        SurvivalRules.ApplyCombatLevel(CombatState, level);
        if (levelUp)
        {
            // Grant the new capacity while preserving damage taken before leveling up.
            CombatState.Health += CombatState.MaxHealth - previousMaxHealth;
            CombatState.Shield += CombatState.MaxShield - previousMaxShield;
        }
        CombatState.Health = Mathf.Min(CombatState.Health, CombatState.MaxHealth);
        CombatState.Shield = Mathf.Min(CombatState.Shield, CombatState.MaxShield);
    }

    internal bool SuppressWeaponsWhileInvulnerable { get; set; }

    private void ConfigureAircraftSpec(AircraftClassSpec spec)
    {
        ResetOnlineLaser();
        OnlineLaserSpec = SupportsOnlineLaser ? spec.TrainingLaser : null;
        if (OnlineLaserSpec is { } laser)
        {
            if (_laserRay == null)
            {
                _laserRay = new RayCast3D { Enabled = false, CollisionMask = CombatSimulation.FlightCollisionMask };
                AddChild(_laserRay);
                _laserRay.AddException(this);
            }
            _laserRay.Position = laser.MuzzleOffset;
        }
        ApprovedClassId = spec.ClassId;
        spec.ApplyToFlightConfig(Config, invertPitch: false);
    }

    internal void ResetInputSequence()
    {
        if (ApprovedClassId == AircraftClassId.Colossus) Flight.Throttle = 0;
        LastAcceptedInputSeq = 0; _latestSample = default;
        _latestButtons = _previousButtons = InputButtons.None;
        _hoverState.Cancel();
        ResetOnlineLaser();
    }

    public bool AcceptClientInput(in ClientInputPacket pkt)
    {
        // Drop duplicate or out-of-order packets
        if (pkt.Seq <= LastAcceptedInputSeq)
        {
            RejectedStaleOrInvalidPackets++;
            return false;
        }

        // Validate & sanitize floats against NaN/Infinity or out-of-bounds injection
        if (!float.IsFinite(pkt.ThrottleAxis) || !float.IsFinite(pkt.Pitch) ||
            !float.IsFinite(pkt.Yaw) || !float.IsFinite(pkt.Roll))
        {
            RejectedStaleOrInvalidPackets++;
            return false;
        }

        if (Mathf.Abs(pkt.ThrottleAxis) > 1.05f || Mathf.Abs(pkt.Pitch) > 1.05f ||
            Mathf.Abs(pkt.Yaw) > 1.05f || Mathf.Abs(pkt.Roll) > 1.05f)
        {
            RejectedStaleOrInvalidPackets++;
        }

        LastAcceptedInputSeq = pkt.Seq;
        _timeSinceInput = 0f;
        _latestSample = new FlightInputSample(
            Mathf.Clamp(pkt.ThrottleAxis, -1.0f, 1.0f),
            Mathf.Clamp(pkt.Pitch, -1.0f, 1.0f),
            Mathf.Clamp(pkt.Yaw, -1.0f, 1.0f),
            Mathf.Clamp(pkt.Roll, -1.0f, 1.0f),
            (pkt.Buttons & InputButtons.Boost) != 0);

        // Preserve rising-edge triggers between client input packets and server ticks
        InputButtons newlyPressed = pkt.Buttons & ~_latestButtons;
        _latestButtons = pkt.Buttons;
        _previousButtons &= ~newlyPressed;
        return true;
    }

    public void StepServerTick(float dt, bool weaponsAllowed)
    {
        _timeSinceInput += dt;
        if (_timeSinceInput > .5f) { _latestSample = default; _latestButtons = InputButtons.None; }
        if (!CombatState.IsAlive)
        {
            _previousButtons = _latestButtons;
            return;
        }

        InputButtons justPressed = _latestButtons & ~_previousButtons;
        _previousButtons = _latestButtons;

        if (CarrierFlightStep?.Invoke(this, dt, _latestButtons) == true) return;

        if (Flight.Departure is { } departure)
        {
            departure.Step(this, Flight, Config, dt);
            _combatSim?.ResolveFlightCollision(this, hitWater: false);
            return;
        }

        if (AllowManualReset && (justPressed & InputButtons.ManualReset) != 0)
        {
            ResetToTeamSpawn();
            return;
        }

        if (CombatState.PendingHyperDashBoostGrant)
        {
            CombatState.PendingHyperDashBoostGrant = false;
            Flight.BoostEnergy = Mathf.Min(Config.MaxBoostEnergy, Flight.BoostEnergy + 35.0f);
        }
        Flight.IsHyperDashActive = CombatState.IsHyperDashing;

        bool hoverRequested = (_latestButtons & InputButtons.Hover) != 0;
        if (hoverRequested && !_hoverState.IsHovering)
            _hoverState.BeginBraking(Flight.Throttle);
        else if (!hoverRequested && _hoverState.IsHovering)
            _hoverState.BeginAcceleration();

        if (_hoverState.IsActive)
        {
            GlobalBasis = _hoverState.Step(GlobalBasis, Velocity, _latestSample, Config, Flight, dt);
        }
        else
        {
            GlobalBasis = FlightSimulation.Step(
                GlobalBasis,
                GlobalPosition.Y,
                _latestSample,
                Config,
                Flight,
                dt);
        }

        Velocity = Flight.Velocity;
        MoveAndSlide();
        Flight.AltitudeMeters = GlobalPosition.Y - Config.SeaLevelY;

        bool hitWater = GlobalPosition.Y <= Config.SeaLevelY + Config.WaterCrashMargin;
        if (_combatSim?.ResolveFlightCollision(this, hitWater) == true)
        {
            return;
        }

        bool localWeaponsAllowed = weaponsAllowed && (!SuppressWeaponsWhileInvulnerable || CombatState.InvulnerableTimer <= 0f)
            && (IsPositionWeaponsSuppressed == null || !IsPositionWeaponsSuppressed(GlobalPosition));
        if (localWeaponsAllowed && _combatSim != null)
        {
            if ((justPressed & InputButtons.ShieldAbility) != 0)
            {
                if (CombatState.Titanclaw != null) _combatSim.TryActivateTitanclaw(ActorId, Flight, TitanclawAbility.Dominion);
                else _combatSim.TryActivateShieldOvercharge(ActorId);
            }
            if (CombatState.Titanclaw != null)
            {
                if ((justPressed & InputButtons.DragonCrown) != 0)
                    _combatSim.TryActivateTitanclaw(ActorId, Flight, TitanclawAbility.Crown);
                if ((justPressed & InputButtons.OmegaSingularity) != 0)
                    _combatSim.TryActivateTitanclaw(ActorId, Flight, TitanclawAbility.Singularity);
            }
            if ((justPressed & InputButtons.FireMissile) != 0)
            {
                _combatSim.TryFireMissile(ActorId);
            }
            bool gunHeld = (_latestButtons & InputButtons.FireGun) != 0;
            if (OnlineLaserSpec is { } laser && _laserRay != null)
            {
                if (ApprovedClassId == AircraftClassId.Colossus)
                {
                    Vector3 aim = -GlobalBasis.Z + Vector3.Up * _latestSample.PitchInput * .8f;
                    if (_combatSim.GetActor(CombatState.CandidateTargetId) is { } target)
                        aim = (target.CombatPosition - _laserRay.GlobalPosition).Normalized();
                    _laserRay.LookAt(_laserRay.GlobalPosition + aim, Vector3.Up);
                }
                StepOnlineLaser(laser, _laserRay, gunHeld && _timeSinceInput <= 0.25f, dt);
            }
            else if (gunHeld)
            {
                _combatSim.TryFireGun(ActorId);
            }
        }
        else ResetOnlineLaser();
    }

    private void StepOnlineLaser(TrainingLaserSpec spec, RayCast3D ray, bool held, float dt)
    {
        if (spec.Heavy is { } heavy && _combatSim != null)
        {
            _heavyLaserCycle.Step(held, dt, this, _combatSim, ray, heavy);
            OnlineLaserSample = _heavyLaserCycle.Sample;
            return;
        }
        if (ApprovedClassId == AircraftClassId.Colossus && held && _laserCycle.Phase == LaserFirePhase.Idle)
            _laserCycle.Reset();
        LaserFirePhase previous = _laserCycle.Phase;
        float damageTime = _laserCycle.Step(held, dt, spec.ChargeSeconds, spec.MaxDurationSeconds);
        LaserFirePhase phase = _laserCycle.Phase;
        if (phase == LaserFirePhase.Idle)
        {
            OnlineLaserSample = null;
            return;
        }

        if (phase == LaserFirePhase.Firing && previous != LaserFirePhase.Firing)
        {
            _laserHitCounted = false;
            _combatSim?.BeginLaser(this);
        }

        Vector3 origin = ray.GlobalPosition;
        Vector3 endpoint = origin - ray.GlobalBasis.Z.Normalized() * spec.MaxRangeMeters;
        Vector3 normal = Vector3.Zero;
        if (phase == LaserFirePhase.Firing || damageTime > 0f)
        {
            LaserRayHit hit = LaserRayHit.Trace(ray, spec.MaxRangeMeters, _combatSim?.HasOcean ?? true);
            endpoint = hit.Endpoint;
            normal = hit.Normal;
            if (damageTime > 0f && hit.Collider is ICombatActor target && _combatSim != null
                && _combatSim.ApplyLaserDamage(this, target, spec.DamagePerSecond * damageTime *
                    (SurvivalLevel > 0 ? SurvivalRules.WeaponMultiplier(SurvivalLevel) : 1f), endpoint, !_laserHitCounted))
                _laserHitCounted = true;
        }
        else if (phase == LaserFirePhase.Cooldown && OnlineLaserSample is { } last)
        {
            origin = last.Origin;
            endpoint = last.Endpoint;
            normal = last.Normal;
        }
        OnlineLaserSample = new LaserBeamSample(ActorId, phase, _laserCycle.Elapsed, origin, endpoint, normal);
    }

    internal void ResetOnlineLaser()
    {
        _laserCycle.Reset();
        _heavyLaserCycle.Reset();
        OnlineLaserSample = null;
    }

    public void ApplySupplyDropReward()
    {
        if (!CombatState.IsAlive)
        {
            return;
        }

        CombatState.Health = CombatState.MaxHealth;
        CombatState.Shield = CombatState.MaxShield;
        CombatState.AbilityActiveTimer = Mathf.Max(CombatState.AbilityActiveTimer, 6.0f);
        CombatState.AbilityCooldownTimer = 0.0f;
        CombatState.MissileCharges = CombatState.MaxMissileCharges;
        CombatState.MissileRechargeTimer = 0.0f;
        Flight.BoostEnergy = Config.MaxBoostEnergy;
    }

    public void SetEliminationAircraftActive(bool active)
    {
        CombatState.AllowAutoRespawn = false;
        CombatState.IsAlive = active;
        CombatState.RespawnTimer = 0.0f;
        if (active) OnCombatRespawned();
        else OnCombatDestroyed();
    }

    public void ResetToTeamSpawn(Transform3D? initialSpawn = null)
    {
        _hoverState.Cancel();
        ResetOnlineLaser();
        SpawnTransform = initialSpawn ?? (CustomSpawnLocator != null
            ? CustomSpawnLocator(this)
            : DominationSimulation.GetTeamSlotSpawn(TeamId, SlotIndex % 4));
        GlobalTransform = SpawnTransform;
        Flight.Reset(Config, SpawnTransform.Basis, SpawnTransform.Origin.Y);
        Velocity = Flight.Velocity;
        if (_combatSim != null && CombatState.IsAlive)
        {
            CombatState.Health = CombatState.MaxHealth;
            CombatState.Shield = CombatState.MaxShield;
        }
    }

    public void OnCombatDestroyed()
    {
        _hoverState.Cancel();
        ResetOnlineLaser();
        Flight.Departure = null;
        Velocity = Vector3.Zero;
        SetCollisionEnabled(false);
    }

    internal void BeginRunwayDeparture(RunwayDeparture departure)
    {
        _hoverState.Cancel();
        ResetOnlineLaser();
        _latestSample = default;
        _latestButtons = _previousButtons = InputButtons.None;
        departure.Begin(this, Flight, Config, CombatState);
    }

    public void OnCombatRespawned()
    {
        SetCollisionEnabled(true);
        ResetToTeamSpawn();
    }

    private void SetCollisionEnabled(bool enabled)
    {
        foreach (Node child in GetChildren())
            if (child is CollisionShape3D shape)
                shape.SetDeferred(CollisionShape3D.PropertyName.Disabled, !enabled);
    }
}
