using Godot;
using SkyBattle3D.Combat;
using SkyBattle3D.Flight;

namespace SkyBattle3D.Network;

internal sealed partial class SurvivalScoutDrone : CharacterBody3D, ICombatActor
{
    internal static AircraftClassSpec Spec { get; } = AircraftCatalog.Get(AircraftClassId.FalconX) with
    {
        MaxHealth = SurvivalScoutProtocol.MaxHealth,
        MaxShield = 0,
        GunDamage = 0,
        GunFireInterval = 0.65f,
        MaxMissileCharges = 0
    };

    public int ActorId { get; init; }
    public int TeamId => SurvivalScoutProtocol.TeamId;
    public string DisplayName => "Scout Drone X1";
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
            Shape = new BoxShape3D { Size = new Vector3(11.64f, 2.4f, 7.61f) },
            Position = new Vector3(0, 0.33f, -0.1f)
        });
    }

    public void OnCombatDestroyed() => SetDeferred(CollisionObject3D.PropertyName.CollisionLayer, 0);
    public void OnCombatRespawned() { }
}
