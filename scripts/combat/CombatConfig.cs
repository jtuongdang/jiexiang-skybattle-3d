using Godot;

namespace SkyBattle3D.Combat;

/// <summary>
/// Shared arcade combat balance resource used identically by Player and Bot combatants.
/// Decoupled from HUD, camera, and VFX so dedicated server multiplayer can run the exact same rules.
/// </summary>
[GlobalClass]
public partial class CombatConfig : Resource
{
    public const float DefaultMissileLockAcquireSeconds = 0.60f;

    [ExportGroup("Health, Shield & Respawn")]
    [Export] public float MaxHealth { get; set; } = 1000.0f;
    [Export] public float MaxShield { get; set; } = 300.0f;
    [Export] public float ShieldRegenPerSecond { get; set; } = 48.0f;
    [Export] public float ShieldRegenDelaySeconds { get; set; } = 4.2f;
    [Export] public float ShieldAbilityCooldown { get; set; } = 14.0f;
    [Export] public float ShieldAbilityDuration { get; set; } = 3.5f;
    [Export] public float ShieldAbilityInstantRestore { get; set; } = 160.0f;
    [Export] public float RespawnDelaySeconds { get; set; } = 2.4f;
    [Export] public float SpawnInvulnerabilitySeconds { get; set; } = 1.8f;

    [ExportGroup("Arcade Autocannon (Left Mouse)")]
    [Export] public float GunFireInterval { get; set; } = 0.095f;
    [Export] public float GunMuzzleSpeed { get; set; } = 740.0f;
    [Export] public float GunMaxRange { get; set; } = 980.0f;
    [Export] public float GunDamage { get; set; } = 52.0f;
    [Export] public float AircraftHitRadius { get; set; } = 5.4f;

    [ExportGroup("Homing Missile (Right Mouse / E)")]
    [Export] public int MaxMissileCharges { get; set; } = 2;
    [Export] public float MissileRechargeSeconds { get; set; } = 5.0f;
    [Export] public float MissileLockRange { get; set; } = 1180.0f;
    [Export] public float MissileLockConeDegrees { get; set; } = 18.5f;
    [Export] public float MissileLockAcquireSeconds { get; set; } = DefaultMissileLockAcquireSeconds;
    [Export] public float MissileLockDecayRate { get; set; } = 1.55f;
    [Export] public float MissileSpeed { get; set; } = 350.0f;
    [Export] public float MissileTurnRateDegrees { get; set; } = 72.0f;
    [Export] public float MissileDamage { get; set; } = 440.0f;
    [Export] public float MissileProximityRadius { get; set; } = 8.2f;
    [Export] public float MissileMaxLifetime { get; set; } = 5.5f;
}
