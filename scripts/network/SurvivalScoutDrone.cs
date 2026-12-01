using Godot;
using SkyBattle3D.Combat;
using SkyBattle3D.Flight;

namespace SkyBattle3D.Network;

internal sealed partial class SurvivalScoutDrone : CharacterBody3D, ICombatActor
{
    internal static AircraftClassSpec CreateSpec(SurvivalDroneTuning tuning) =>
        AircraftCatalog.Get(AircraftClassId.FalconX) with
        {
            MaxHealth = tuning.Health, MaxShield = 0, GunDamage = tuning.Damage,
            GunFireInterval = tuning.FireInterval, MaxMissileCharges = 0
        };

    internal SurvivalDroneKind Kind { get; init; }
    public int ActorId { get; init; }
    public int TeamId => SurvivalScoutProtocol.TeamId;
    public string DisplayName => SurvivalNpcModels.DroneName(Kind);
    public Vector3 CombatPosition => GlobalPosition;
    public Vector3 CombatVelocity => Velocity;
    public Basis CombatBasis => GlobalBasis;
    public float CombatHitRadius => 6f;
    public CombatantState CombatState { get; } = new()
    {
        AllowAutoRespawn = false
    };

    public override void _Ready()
    {
        CollisionLayer = 4;
        CollisionMask = 0;
        AddChild(new CollisionShape3D
        {
            Shape = new BoxShape3D { Size = Kind == SurvivalDroneKind.ScoutX1 ? new Vector3(11.64f, 2.4f, 7.61f) : new Vector3(9f, 9f, 10f) },
            Position = new Vector3(0, 0.33f, -0.1f)
        });
    }

    public void OnCombatDestroyed() => SetDeferred(CollisionObject3D.PropertyName.CollisionLayer, 0);
    public void OnCombatRespawned() { }
}
