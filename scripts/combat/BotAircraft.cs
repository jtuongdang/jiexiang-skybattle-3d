using System.Collections.Generic;
using Godot;
using SkyBattle3D.Domination;
using SkyBattle3D.Flight;
using SkyBattle3D.Network;

namespace SkyBattle3D.Combat;

public enum BotTacticalState
{
    Patrol = 0,
    Engage = 1,
    EvadeBreakOff = 2,
    Reengage = 3
}

/// <summary>
/// AI-controlled fighter supporting both Allied Blue Team (Team 1) and Enemy Red Team (Team 2),
/// sharing the exact same FlightSimulation, CombatSimulation, and DominationSimulation rules as the player.
/// Distributes bots intelligently across Capture Zones A, B, and C to capture, contest, and defend without clumping.
/// </summary>
public partial class BotAircraft : CharacterBody3D, ICombatActor
{
    [Export] public int BotActorId { get; set; } = 101;
    [Export] public int BotTeamId { get; set; } = 2;
    [Export] public int TeamSlotIndex { get; set; } = 0;
    [Export] public string BotCallsign { get; set; } = "Crimson-01";
    [Export] public bool AllowAttackingEnemies { get; set; } = true;
    [Export] public AircraftClassId BotClassId { get; set; } = AircraftClassId.FalconX;
    [Export] public bool AllowAutoRespawnOnDeath { get; set; } = true;
    internal int? RestrictedLockTargetId { get; set; }
    internal SurvivalBotLayer? SurvivalPilot { get; private set; }
    [Export(PropertyHint.Range, "0.2,1.0,0.05")] public float BeginnerTurnCap { get; set; } = 0.60f;
    [Export(PropertyHint.Range, "0.2,0.95,0.05")] public float CruiseThrottleCap { get; set; } = 0.56f;
    [Export(PropertyHint.Range, "0.5,6.0,0.25")] public float AimDispersionDegrees { get; set; } = 3.5f;

    public int ActorId => BotActorId;
    public int TeamId => BotTeamId;
    public string DisplayName => BotCallsign;
    public Vector3 CombatPosition => GlobalPosition;
    public Vector3 CombatVelocity => Velocity;
    public Basis CombatBasis => GlobalBasis;
    public CombatantState CombatState { get; } = new();

    public FlightConfig Config { get; private set; } = new();
    public FlightState Flight { get; } = new();
    public BotTacticalState TacticalState { get; private set; } = BotTacticalState.Patrol;
    public Vector3 PatrolAnchor { get; set; } = new(0.0f, 145.0f, -240.0f);
    public float PatrolRadius { get; set; } = 155.0f;
    public string AssignedZoneId { get; private set; } = string.Empty;
    public System.Func<BotAircraft, Transform3D>? CustomRespawnLocator { get; set; }

    private CombatSimulation? _combatSim;
    private DominationSimulation? _domSim;
    private IReadOnlyList<BotAircraft>? _teamBotsRef;
    private ICombatActor? _currentEnemy;
    private AircraftVisuals? _visuals;
    private uint _liveCollisionLayer;
    private Transform3D _spawnTransform;

    private float _stateTimer;
    private float _objectiveReevalTimer;
    private float _orbitAngle;
    private float _burstTimer;
    private float _burstCooldown = 1.8f;
    private float _missileFireCooldown = 7.5f;
    private Vector3 _evadeOffset = new(240.0f, 140.0f, -200.0f);
    private float _lastKnownHealth = 1300.0f;

    public void Initialize(
        CombatSimulation combatSim,
        ICombatActor? fixedPrimaryEnemy,
        int actorId,
        string callsign,
        Transform3D spawnTransform,
        Vector3 patrolAnchor,
        bool allowAttack,
        int teamId = 2,
        int slotIndex = 0,
        DominationSimulation? domSim = null,
        IReadOnlyList<BotAircraft>? teamBotsRef = null,
        AircraftClassId classId = AircraftClassId.FalconX)
    {
        _combatSim = combatSim;
        _currentEnemy = fixedPrimaryEnemy;
        _domSim = domSim;
        _teamBotsRef = teamBotsRef;
        BotActorId = actorId;
        BotTeamId = teamId;
        TeamSlotIndex = slotIndex;
        BotCallsign = callsign;
        BotClassId = classId;
        _spawnTransform = spawnTransform;
        PatrolAnchor = patrolAnchor;
        AllowAttackingEnemies = allowAttack;
        _orbitAngle = (actorId % 7) * 0.95f;
        _objectiveReevalTimer = (slotIndex % 4) * 0.4f;

        AircraftClassSpec spec = AircraftCatalog.Get(classId);
        Config = spec.BuildBotFlightConfig(CruiseThrottleCap);
        Config.DisplayName = BotCallsign;
        CombatState.AllowAutoRespawn = AllowAutoRespawnOnDeath;
        CombatState.ApplyAircraftSpec(spec, combatSim.Config.SpawnInvulnerabilitySeconds, clearStats: true);
        _visuals?.SetAircraftClass(classId);

        GlobalTransform = spawnTransform;
        TintTeamAccent(BotTeamId);
        Flight.Reset(Config, spawnTransform.Basis, spawnTransform.Origin.Y);
        Velocity = Flight.Velocity;
        _combatSim.RegisterActor(this, clearStats: true);
        CombatState.AllowAutoRespawn = AllowAutoRespawnOnDeath;
        _lastKnownHealth = CombatState.Health + CombatState.Shield;
    }

    public override void _Ready()
    {
        AircraftClassSpec spec = AircraftCatalog.Get(BotClassId);
        Config = spec.BuildBotFlightConfig(CruiseThrottleCap);
        Config.DisplayName = BotCallsign;

        _visuals = GetNodeOrNull<AircraftVisuals>("VisualRoot");
        _visuals?.SetAircraftClass(BotClassId);
        _liveCollisionLayer = CollisionLayer;
        if (_spawnTransform == default)
        {
            _spawnTransform = GlobalTransform;
        }

        TintTeamAccent(BotTeamId);
        Flight.Reset(Config, GlobalTransform.Basis, GlobalTransform.Origin.Y);
        Velocity = Flight.Velocity;
    }

    internal void ConfigureSurvivalPilot(SurvivalBotLayer profile)
    {
        SurvivalPilot = profile;
        RestrictedLockTargetId = -1;
        var classId = profile.Ability switch
        {
            SurvivalBotAbility.Boost => AircraftClassId.ViperR,
            SurvivalBotAbility.Stealth => AircraftClassId.PhantomV,
            SurvivalBotAbility.Barrage => AircraftClassId.TitanG,
            _ => AircraftClassId.FalconX
        };
        var spec = AircraftCatalog.Get(classId) with
        {
            MaxHealth = profile.EffectiveHealth, MaxShield = profile.EffectiveShield, GunDamage = profile.EffectiveDamage,
            GunFireInterval = profile.FireInterval, MaxMissileCharges = profile.Missiles,
            MaxThrottleSpeed = profile.Speed, BoostMaxSpeed = profile.Speed * 1.4f,
            PitchSpeedDeg = 76f + profile.Skill * 5f, YawSpeedDeg = 45f + profile.Skill * 4f
        };
        AimDispersionDegrees = 3.6f - .52f * profile.Skill;
        BeginnerTurnCap = .55f + .08f * profile.Skill;
        Config = spec.BuildFlightConfig();
        Flight.Reset(Config, GlobalBasis, GlobalPosition.Y);
        Flight.Throttle = CruiseThrottleCap;
        CombatState.ApplyAircraftSpec(spec, _combatSim?.Config.SpawnInvulnerabilitySeconds ?? 0f);
        _lastKnownHealth = CombatState.Health + CombatState.Shield;
        _missileFireCooldown = 3f + (TeamSlotIndex % 4) * .75f;
    }

    internal void SetSurvivalOpponent(ICombatActor? opponent)
    {
        if (!ReferenceEquals(_currentEnemy, opponent))
        {
            CombatState.CandidateTargetId = -1;
            CombatState.LockProgress01 = 0f;
        }
        _currentEnemy = opponent;
        RestrictedLockTargetId = opponent?.ActorId ?? -1;
    }

    public override void _PhysicsProcess(double delta)
    {
        if (!CombatState.IsAlive)
        {
            return;
        }

        float dt = (float)delta;

        if (_domSim != null && _domSim.IsMatchActive)
        {
            UpdateDominationObjective(dt);
        }

        if (Flight.Departure is { } departure)
        {
            departure.Step(this, Flight, Config, dt);
            _combatSim?.ResolveFlightCollision(this, hitWater: false);
            _visuals?.UpdateVisualState(Flight.Throttle, false, 0, 0, dt);
            return;
        }

        if (_currentEnemy is GodotObject target && (!IsInstanceValid(target) || target is Node { } targetNode && targetNode.IsQueuedForDeletion()))
        {
            _currentEnemy = null;
        }

        if (SurvivalPilot == null) RefreshNearestEnemyTarget();
        UpdateTacticalStateMachine(dt);

        Vector3 desiredPoint = ComputeDesiredSteerPoint(dt);
        FlightInputSample aiInput = ComputeSteeringInput(desiredPoint);

        Flight.IsHyperDashActive = CombatState.IsHyperDashing;
        GlobalBasis = FlightSimulation.Step(
            GlobalBasis,
            GlobalPosition.Y,
            aiInput,
            Config,
            Flight,
            dt);

        Velocity = Flight.Velocity;
        MoveAndSlide();
        bool hitWater = GlobalPosition.Y <= Config.SeaLevelY + Config.WaterCrashMargin;
        if (_combatSim?.ResolveFlightCollision(this, hitWater) == true)
        {
            return;
        }

        if (_combatSim?.HasOcean != false && GlobalPosition.Y < 28.0f)
        {
            GlobalPosition = new Vector3(GlobalPosition.X, Mathf.Max(GlobalPosition.Y + 12.0f, 62.0f), GlobalPosition.Z);
            GlobalBasis = Basis.LookingAt(new Vector3(-GlobalBasis.Z.X, 0.28f, -GlobalBasis.Z.Z).Normalized(), Vector3.Up);
        }

        HandleBotWeapons(dt);

        float normRoll = Flight.SmoothedRollRateRad / Mathf.Max(0.1f, Mathf.DegToRad(Config.RollSpeedDeg));
        float normPitch = Flight.SmoothedPitchRateRad / Mathf.Max(0.1f, Mathf.DegToRad(Config.PitchSpeedDeg));
        _visuals?.UpdateVisualState(Flight.Throttle, Flight.IsBoosting, normRoll, normPitch, dt);
    }

    public void OnCombatDestroyed()
    {
        Flight.Departure = null;
        Visible = false;
        CollisionLayer = 0;
        Velocity = Vector3.Zero;
    }

    internal void BeginRunwayDeparture(RunwayDeparture departure) => departure.Begin(this, Flight, Config, CombatState);

    public void OnCombatRespawned()
    {
        Transform3D respawnXf = CustomRespawnLocator != null
            ? CustomRespawnLocator(this)
            : (_domSim != null && _domSim.IsMatchActive
                ? _domSim.GetBattlefieldSpawn(BotTeamId, TeamSlotIndex)
                : new Transform3D(_spawnTransform.Basis, _spawnTransform.Origin + new Vector3(Mathf.Cos(_orbitAngle) * 120.0f, 20.0f, Mathf.Sin(_orbitAngle) * 120.0f)));

        GlobalTransform = respawnXf;
        Flight.Reset(Config, respawnXf.Basis, respawnXf.Origin.Y);
        Velocity = Flight.Velocity;
        TacticalState = BotTacticalState.Patrol;
        _stateTimer = 0.0f;
        _objectiveReevalTimer = 0.0f;
        _lastKnownHealth = CombatState.Health + CombatState.Shield;

        Visible = true;
        CollisionLayer = _liveCollisionLayer;
    }

    private void UpdateDominationObjective(float dt)
    {
        _objectiveReevalTimer -= dt;
        if (_objectiveReevalTimer > 0.0f && !string.IsNullOrEmpty(AssignedZoneId))
        {
            return;
        }

        _objectiveReevalTimer = 2.4f;
        if (_domSim == null || _domSim.Zones.Count == 0)
        {
            return;
        }

        CaptureZoneState? bestZone = null;
        float bestUtility = -9999.0f;

        for (int i = 0; i < _domSim.Zones.Count; i++)
        {
            CaptureZoneState z = _domSim.Zones[i];
            float score = 0.0f;

            if (z.IsContested)
            {
                score += 78.0f; // High priority: help win contested zone
            }
            else if (z.OwnerTeam == DominationSimulation.TeamNeutral)
            {
                score += 68.0f; // Capture neutral zone
            }
            else if (z.OwnerTeam != BotTeamId)
            {
                score += 56.0f; // Attack enemy-held zone
            }
            else
            {
                // Owned by our team: urgent if enemy is stealing it, modest patrol value otherwise
                score += (z.CapturingTeam != 0 && z.CapturingTeam != BotTeamId) ? 84.0f : 24.0f;
            }

            // Role preference spreads initial opening rollout across A (slot 0), B (slot 1), C (slot 2)
            if (TeamSlotIndex % 3 == i)
            {
                score += 18.0f;
            }

            // Anti-clumping penalty: discourage stacking more than 2 friendly bots on the same point
            int alliesAssigned = CountTeammatesAssignedTo(z.Id);
            score -= alliesAssigned * 36.0f;

            // Slight proximity bonus so bots don't ping-pong across the whole 2km map unnecessarily
            float dist = GlobalPosition.DistanceTo(z.WorldPosition);
            score -= dist * 0.008f;

            if (score > bestUtility)
            {
                bestUtility = score;
                bestZone = z;
            }
        }

        if (bestZone != null)
        {
            AssignedZoneId = bestZone.Id;
            // Orbit comfortably inside the [18m..320m] capture cylinder at radius ~135m, altitude ~155m!
            float altitude = 155f;
            PatrolAnchor = new Vector3(bestZone.WorldPosition.X, altitude + (TeamSlotIndex % 3) * 18f, bestZone.WorldPosition.Z);
            PatrolRadius = 135.0f;
        }
    }

    private int CountTeammatesAssignedTo(string zoneId)
    {
        if (_teamBotsRef == null)
        {
            return 0;
        }

        int count = 0;
        foreach (BotAircraft b in _teamBotsRef)
        {
            if (b != this && b.BotTeamId == BotTeamId && b.CombatState.IsAlive && b.AssignedZoneId == zoneId)
            {
                count++;
            }
        }
        return count;
    }

    private void RefreshNearestEnemyTarget()
    {
        if (_combatSim == null || !AllowAttackingEnemies)
        {
            return;
        }

        // In Domination or multi-bot fights, pick the nearest alive enemy near us or our objective
        ICombatActor? nearest = null;
        float bestDist = 920.0f;

        foreach (ICombatActor actor in _combatSim.Actors.Values)
        {
            if (actor.ActorId == ActorId || actor.TeamId == BotTeamId || !actor.CombatState.IsAlive)
            {
                continue;
            }

            float d = GlobalPosition.DistanceTo(actor.CombatPosition);
            if (actor.CombatState.IsStealthCloaked && d > CombatSimulation.StealthDetectionRangeMeters)
            {
                continue;
            }
            if (d < bestDist)
            {
                bestDist = d;
                nearest = actor;
            }
        }

        if (nearest != null || (_currentEnemy != null && !_currentEnemy.CombatState.IsAlive))
        {
            _currentEnemy = nearest;
        }
    }

    private void UpdateTacticalStateMachine(float dt)
    {
        _stateTimer += dt;
        float combinedHp = CombatState.Health + CombatState.Shield;
        bool recentlyDamaged = combinedHp < _lastKnownHealth - 35.0f;
        _lastKnownHealth = combinedHp;

        if (_currentEnemy == null || !_currentEnemy.CombatState.IsAlive || !AllowAttackingEnemies)
        {
            if (recentlyDamaged && TacticalState != BotTacticalState.EvadeBreakOff)
            {
                EnterEvadeState();
            }
            else if (TacticalState == BotTacticalState.EvadeBreakOff && _stateTimer >= 3.2f)
            {
                TacticalState = BotTacticalState.Patrol;
                _stateTimer = 0.0f;
            }
            else if (TacticalState != BotTacticalState.EvadeBreakOff)
            {
                TacticalState = BotTacticalState.Patrol;
            }
            return;
        }

        float distToEnemy = GlobalPosition.DistanceTo(_currentEnemy.CombatPosition);
        float distFromObjective = GlobalPosition.DistanceTo(PatrolAnchor);

        // In Domination, prioritize reaching/capturing the objective before chasing distant enemies!
        float maxChaseFromZone = _domSim != null && _domSim.IsMatchActive ? 520.0f : 1350.0f;
        if (SurvivalPilot is { } survival) maxChaseFromZone = survival.EngagementRadius;

        switch (TacticalState)
        {
            case BotTacticalState.Patrol:
                if (distToEnemy < (SurvivalPilot != null ? 1100f : 680f) && distFromObjective < maxChaseFromZone &&
                    _stateTimer > (SurvivalPilot is { } pilot ? 1.5f - .2f * pilot.Skill : 1.5f))
                {
                    TacticalState = BotTacticalState.Engage;
                    _stateTimer = 0.0f;
                }
                break;

            case BotTacticalState.Engage:
                if (distToEnemy < 140.0f || _stateTimer > 6.5f || (recentlyDamaged && _stateTimer > 2.2f) ||
                    (SurvivalPilot is { Skill: >= 3 } && _stateTimer > .65f && CombatState.IncomingMissileCount > 0))
                {
                    EnterEvadeState();
                }
                else if (distFromObjective > maxChaseFromZone)
                {
                    TacticalState = BotTacticalState.Reengage;
                    _stateTimer = 0.0f;
                }
                break;

            case BotTacticalState.EvadeBreakOff:
                if (_stateTimer >= 3.4f)
                {
                    TacticalState = BotTacticalState.Reengage;
                    _stateTimer = 0.0f;
                }
                break;

            case BotTacticalState.Reengage:
                if (distFromObjective < 240.0f || _stateTimer >= 3.8f)
                {
                    TacticalState = BotTacticalState.Patrol;
                    _stateTimer = 0.0f;
                }
                break;
        }
    }

    private void EnterEvadeState()
    {
        TacticalState = BotTacticalState.EvadeBreakOff;
        _stateTimer = 0.0f;
        float side = GD.Randf() > 0.5f ? 1.0f : -1.0f;
        Basis b = GlobalBasis.Orthonormalized();
        _evadeOffset = GlobalPosition + b.X * (side * 260.0f) + Vector3.Up * 55.0f + (-b.Z) * 220.0f;
        if (SurvivalPilot == null) _evadeOffset.Y = Mathf.Clamp(_evadeOffset.Y, 110.0f, 275.0f);
    }

    private Vector3 ComputeDesiredSteerPoint(float dt)
    {
        _orbitAngle += dt * (SurvivalPilot != null ? .19f : .48f);

        Vector3 targetPoint = TacticalState switch
        {
            BotTacticalState.Engage when _currentEnemy != null =>
                _currentEnemy.CombatPosition + _currentEnemy.CombatVelocity * 0.30f,
            BotTacticalState.EvadeBreakOff => _evadeOffset,
            BotTacticalState.Reengage => PatrolAnchor,
            _ => PatrolAnchor + new Vector3(
                Mathf.Cos(_orbitAngle) * PatrolRadius,
                Mathf.Sin(_orbitAngle * 2.0f) * 16.0f,
                Mathf.Sin(_orbitAngle) * PatrolRadius)
        };

        if (SurvivalPilot is { } pilot)
        {
            if (TacticalState == BotTacticalState.Engage && _currentEnemy is { } enemy && _combatSim != null)
            {
                float flightTime = Mathf.Min(.65f, GlobalPosition.DistanceTo(enemy.CombatPosition) / _combatSim.Config.GunMuzzleSpeed);
                targetPoint = enemy.CombatPosition + enemy.CombatVelocity * (flightTime * (.60f + .09f * pilot.Skill));
            }
            targetPoint = PatrolAnchor + (targetPoint - PatrolAnchor).LimitLength(pilot.EngagementRadius - 180f);
            targetPoint.Y = Mathf.Clamp(targetPoint.Y, SurvivalMapLayout.ScoutPatrolFloor + 130f, PatrolAnchor.Y + 650f);
            if (GlobalPosition.Y < SurvivalMapLayout.ScoutPatrolFloor + 90f) targetPoint.Y = PatrolAnchor.Y + 190f;
            return targetPoint;
        }

        // Stay inside the coastal capture altitude band.
        float maxAlt = _domSim != null && _domSim.IsMatchActive ? 275.0f : 380.0f;
        targetPoint.Y = Mathf.Clamp(targetPoint.Y, 95.0f, maxAlt);
        if (GlobalPosition.Y < 68.0f)
        {
            targetPoint.Y = 145.0f;
        }

        return targetPoint;
    }

    private FlightInputSample ComputeSteeringInput(Vector3 targetPoint)
    {
        Vector3 toTarget = (targetPoint - GlobalPosition).Normalized();
        Basis b = GlobalBasis.Orthonormalized();
        Vector3 right = b.X.Normalized();
        Vector3 up = b.Y.Normalized();
        Vector3 forward = (-b.Z).Normalized();

        float cap = BeginnerTurnCap;
        float pitchCmd = Mathf.Clamp(toTarget.Dot(up) * 2.2f, -cap, cap);
        float yawCmd = Mathf.Clamp(toTarget.Dot(right) * 1.9f, -cap, cap);
        if (SurvivalPilot != null && forward.Dot(toTarget) < -.85f && Mathf.Abs(yawCmd) < .12f)
            yawCmd = TeamSlotIndex % 2 == 0 ? cap : -cap;

        Vector3 flatFwd = new Vector3(forward.X, 0.0f, forward.Z).Normalized();
        Vector3 flatDst = new Vector3(toTarget.X, 0.0f, toTarget.Z).Normalized();
        float turnRight = Mathf.Clamp(-flatFwd.Cross(flatDst).Y * 1.9f, -1.0f, 1.0f);
        float currentBank = Mathf.Clamp(-b.X.Y, -1.0f, 1.0f);
        float rollCmd = Mathf.Clamp((turnRight * 0.48f - currentBank) * 2.0f, -cap, cap);

        float distToObjective = GlobalPosition.DistanceTo(PatrolAnchor);
        bool commutingToZone = _domSim != null && _domSim.IsMatchActive && distToObjective > 280.0f;

        float desiredThrottle = commutingToZone
            ? 0.85f
            : (TacticalState == BotTacticalState.EvadeBreakOff ? 0.80f : CruiseThrottleCap);

        float throttleAxis = Mathf.Clamp((desiredThrottle - Flight.Throttle) * 2.5f, -1.0f, 1.0f);
        bool useBoost = (commutingToZone && distToObjective > 650.0f && Flight.BoostEnergy > 55.0f) ||
                        (TacticalState == BotTacticalState.EvadeBreakOff && _stateTimer < 1.1f && Flight.BoostEnergy > 45.0f);

        return new FlightInputSample(throttleAxis, pitchCmd, yawCmd, rollCmd, useBoost);
    }

    private void HandleBotWeapons(float dt)
    {
        if (SurvivalPilot is { Skill: >= 3 } && _combatSim != null && TacticalState == BotTacticalState.EvadeBreakOff &&
            CombatState.AbilityCooldownTimer <= 0f && CombatState.AbilityKind != AircraftAbilityKind.HeavyBarrage &&
            (CombatState.IncomingMissileCount > 0 || CombatState.Health < CombatState.MaxHealth * .45f))
            _combatSim.TryActivateAbility(ActorId);

        if (!AllowAttackingEnemies || _combatSim == null || _currentEnemy == null || !_currentEnemy.CombatState.IsAlive)
        {
            return;
        }

        if (TacticalState != BotTacticalState.Engage)
        {
            return;
        }

        Vector3 toEnemy = _currentEnemy.CombatPosition - GlobalPosition;
        float dist = toEnemy.Length();
        Vector3 forward = (-GlobalBasis.Z).Normalized();
        float alignDot = forward.Dot(toEnemy / Mathf.Max(1.0f, dist));
        if (SurvivalPilot is { } pilot)
        {
            float flightTime = Mathf.Min(.65f, dist / _combatSim.Config.GunMuzzleSpeed);
            alignDot = forward.Dot((toEnemy + _currentEnemy.CombatVelocity * (flightTime * (.60f + .09f * pilot.Skill))).Normalized());
        }

        _burstCooldown -= dt;
        if (_burstTimer > 0.0f)
        {
            _burstTimer -= dt;
            if (dist < 680.0f && alignDot > 0.91f)
            {
                _combatSim.TryFireGun(ActorId, aimDispersionDeg: AimDispersionDegrees);
            }
        }
        else if (_burstCooldown <= 0.0f && dist < 640.0f && alignDot > 0.93f)
        {
            _burstTimer = 0.65f;
            _burstCooldown = 2.6f;
        }

        // Occasional smart active ability [Q] use by class
        if (CombatState.AbilityCooldownTimer <= 0.0f)
        {
            bool shouldUseQ = CombatState.AbilityKind switch
            {
                AircraftAbilityKind.EnergyShield => CombatState.Shield < 80.0f && CombatState.Health < CombatState.MaxHealth * 0.85f,
                AircraftAbilityKind.HyperDash => dist > 520.0f || CombatState.IncomingMissileCount > 0,
                AircraftAbilityKind.HeavyBarrage => dist < 520.0f && alignDot > 0.94f,
                AircraftAbilityKind.RadarStealth => CombatState.IncomingMissileCount > 0 || CombatState.Shield < 60.0f,
                _ => false
            };
            if (shouldUseQ)
            {
                _combatSim.TryActivateAbility(ActorId);
            }
        }

        _missileFireCooldown -= dt;
        if (_missileFireCooldown <= 0.0f && CombatState.HasFullLock && dist > 200.0f && dist < 860.0f &&
            (SurvivalPilot == null || CombatState.CandidateTargetId == _currentEnemy.ActorId))
        {
            if (_combatSim.TryFireMissile(ActorId, SurvivalPilot?.MissileDamage))
            {
                _missileFireCooldown = SurvivalPilot is { } missilePilot ? 13f - missilePilot.Skill : 11.0f;
            }
        }
    }

    private void TintTeamAccent(int teamId)
    {
        Node? activeMeshRoot = _visuals?.GetActiveMeshRoot() ?? GetNodeOrNull("VisualRoot/ModelPivot/RavenX9Model");
        if (activeMeshRoot == null)
        {
            return;
        }

        // Team 1 = Blue, Team 2 = Red, Team >= 10 (FFA) = keep distinct class or vivid amber-magenta enemy hue
        Color albedo = teamId == DominationSimulation.TeamBlue
            ? new Color(0.14f, 0.72f, 1.0f, 1.0f)
            : (teamId == DominationSimulation.TeamRed
                ? new Color(1.0f, 0.16f, 0.22f, 1.0f)
                : AircraftCatalog.Get(BotClassId).AccentColor);
        Color emission = teamId == DominationSimulation.TeamBlue
            ? new Color(0.10f, 0.62f, 1.0f)
            : (teamId == DominationSimulation.TeamRed
                ? new Color(1.0f, 0.12f, 0.18f)
                : albedo.Darkened(0.15f));

        ApplyTeamAccentRecursive(activeMeshRoot, albedo, emission);
    }

    private static void ApplyTeamAccentRecursive(Node node, Color albedo, Color emission)
    {
        if (node is MeshInstance3D mesh && mesh.Mesh != null)
        {
            string name = mesh.Name.ToString();
            for (int s = 0; s < mesh.Mesh.GetSurfaceCount(); s++)
            {
                if (mesh.GetActiveMaterial(s) is not StandardMaterial3D src)
                {
                    continue;
                }

                if (name.Contains("Accent") || name.Contains("Stripe") || name.Contains("Mark") || name.Contains("Chevron") || name.Contains("Light"))
                {
                    StandardMaterial3D mat = (StandardMaterial3D)src.Duplicate();
                    mat.AlbedoColor = albedo;
                    mat.EmissionEnabled = true;
                    mat.Emission = emission;
                    mat.EmissionEnergyMultiplier = 2.2f;
                    mesh.SetSurfaceOverrideMaterial(s, mat);
                }
            }
        }

        foreach (Node child in node.GetChildren())
        {
            ApplyTeamAccentRecursive(child, albedo, emission);
        }
    }
}
