using Godot;
using SkyBattle3D.Flight;

namespace SkyBattle3D.Combat;

public enum WeaponKind
{
    Autocannon = 0,
    HomingMissile = 1,
    Environment = 2,
    MagmaReactor = 3,
    Laser = 4
}

public interface ICombatActor
{
    int ActorId { get; }
    int TeamId { get; }
    string DisplayName { get; }
    Vector3 CombatPosition { get; }
    Vector3 CombatVelocity { get; }
    Basis CombatBasis { get; }
    CombatantState CombatState { get; }
    float CombatHitRadius => 0f;
    void OnCombatDestroyed();
    void OnCombatRespawned();
}

public sealed class CombatantState
{
    // Per-aircraft class configuration (defaults to Falcon X)
    public AircraftClassId AircraftClass { get; set; } = AircraftClassId.FalconX;
    public AircraftClassSpec? SpecOverride { get; set; }
    public AircraftAbilityKind AbilityKind { get; set; } = AircraftAbilityKind.EnergyShield;
    public float MaxHealth { get; set; } = 1000.0f;
    public float MaxShield { get; set; } = 300.0f;
    public float GunDamage { get; set; } = 52.0f;
    public float GunFireInterval { get; set; } = 0.095f;
    public int MaxMissileCharges { get; set; } = 2;
    public float MissileLockAcquireSeconds { get; set; } = CombatConfig.DefaultMissileLockAcquireSeconds;
    public float AbilityDurationSeconds { get; set; } = 3.5f;
    public float AbilityCooldownSeconds { get; set; } = 14.0f;
    public TitanclawReactorState? Titanclaw { get; private set; }
    public bool AllowAutoRespawn { get; set; } = true;

    public float Health { get; set; } = 1000.0f;
    public float Shield { get; set; } = 300.0f;
    public bool IsAlive { get; set; } = true;
    public float TimeSinceLastHit { get; set; } = 99.0f;
    public float RespawnTimer { get; set; }
    public float InvulnerableTimer { get; set; }

    // Unified Active Ability (Q) timers — aliased to ShieldOverchargeTimer/ShieldAbilityCooldownTimer for network compatibility
    public float ShieldOverchargeTimer { get; set; }
    public float ShieldAbilityCooldownTimer { get; set; }

    public float AbilityActiveTimer
    {
        get => ShieldOverchargeTimer;
        set => ShieldOverchargeTimer = value;
    }

    public float AbilityCooldownTimer
    {
        get => ShieldAbilityCooldownTimer;
        set => ShieldAbilityCooldownTimer = value;
    }

    public bool IsShieldOvercharged => AbilityKind == AircraftAbilityKind.EnergyShield && AbilityActiveTimer > 0.0f;
    public bool IsHyperDashing => AbilityKind == AircraftAbilityKind.HyperDash && AbilityActiveTimer > 0.0f;
    public bool IsHeavyBarrageActive => AbilityKind == AircraftAbilityKind.HeavyBarrage && (AbilityActiveTimer > 0.0f || BarrageSalvosRemaining > 0);
    public bool IsStealthCloaked => AbilityKind == AircraftAbilityKind.RadarStealth && AbilityActiveTimer > 0.0f;

    // Titan G Heavy Barrage salvo state & Viper R boost-grant trigger
    public int BarrageSalvosRemaining { get; set; }
    public float BarrageIntervalTimer { get; set; }
    public bool PendingHyperDashBoostGrant { get; set; }

    // Weapons
    public float GunCooldownTimer { get; set; }
    public int MissileCharges { get; set; } = 2;
    public float MissileRechargeTimer { get; set; }

    // Lock-on state
    public int CandidateTargetId { get; set; } = -1;
    public float LockProgress01 { get; set; }
    public bool HasFullLock => CandidateTargetId >= 0 && LockProgress01 >= 0.999f;
    public int IncomingMissileCount { get; set; }

    // Match / Training telemetry
    public int ShotsFired { get; set; }
    public int ShotsHit { get; set; }
    public int MissilesFired { get; set; }
    public int MissilesHit { get; set; }
    public int Kills { get; set; }
    public int Deaths { get; set; }
    public int AbilityActivations { get; set; }

    public void ApplyAircraftSpec(AircraftClassSpec spec, float spawnInvulnSeconds, bool clearStats = false)
    {
        SpecOverride = spec;
        AircraftClass = spec.ClassId;
        Titanclaw = TitanclawDefinition.UsesReactor(spec.ClassId) ? new TitanclawReactorState() : null;
        AbilityKind = spec.AbilityKind;
        MaxHealth = spec.MaxHealth;
        MaxShield = spec.MaxShield;
        GunDamage = spec.GunDamage;
        GunFireInterval = spec.GunFireInterval;
        MaxMissileCharges = spec.MaxMissileCharges;
        MissileLockAcquireSeconds = spec.MissileLockAcquireSeconds;
        AbilityDurationSeconds = spec.AbilityDurationSeconds;
        AbilityCooldownSeconds = spec.AbilityCooldownSeconds;

        Health = MaxHealth;
        Shield = MaxShield;
        IsAlive = true;
        TimeSinceLastHit = 99.0f;
        RespawnTimer = 0.0f;
        InvulnerableTimer = spawnInvulnSeconds;
        AbilityActiveTimer = 0.0f;
        AbilityCooldownTimer = 0.0f;
        BarrageSalvosRemaining = 0;
        BarrageIntervalTimer = 0.0f;
        PendingHyperDashBoostGrant = false;
        GunCooldownTimer = 0.0f;
        MissileCharges = MaxMissileCharges;
        MissileRechargeTimer = 0.0f;
        CandidateTargetId = -1;
        LockProgress01 = 0.0f;
        IncomingMissileCount = 0;

        if (clearStats)
        {
            ShotsFired = 0;
            ShotsHit = 0;
            MissilesFired = 0;
            MissilesHit = 0;
            Kills = 0;
            Deaths = 0;
            AbilityActivations = 0;
        }
    }

    public void ResetFull(CombatConfig cfg, bool clearStats = false)
    {
        AircraftClassSpec spec = SpecOverride ?? AircraftCatalog.Get(AircraftClass);
        ApplyAircraftSpec(spec, cfg.SpawnInvulnerabilitySeconds, clearStats);
    }
}

public sealed class BulletInstance
{
    public int Id { get; init; }
    public int OwnerId { get; init; }
    public int TeamId { get; init; }
    public Vector3 Position;
    public Vector3 PreviousPosition;
    public Vector3 Velocity;
    public float DistanceTraveled;
    public float MaxRange;
    public float Damage;
    public float HitRadiusOverride;
    public bool Active = true;
}

public sealed class MissileInstance
{
    public int Id { get; init; }
    public int VisualAircraftClass { get; init; } = -1;
    public Vector3 VisualLaunchUp { get; init; }
    public int OwnerId { get; init; }
    public int TeamId { get; init; }
    public int TargetActorId { get; set; }
    public Vector3 Position;
    public Vector3 PreviousPosition;
    public Vector3 Direction;
    public float Speed;
    public float TurnRateRad;
    public float Damage;
    public float ProximityRadius;
    public float Age;
    public float MaxLifetime;
    public bool Active = true;
}

public readonly record struct DamageEvent(
    int AttackerId,
    int VictimId,
    WeaponKind Weapon,
    float ShieldAbsorbed,
    float HullDamage,
    bool ShieldJustBroke,
    bool VictimDestroyed,
    Vector3 HitPoint);
