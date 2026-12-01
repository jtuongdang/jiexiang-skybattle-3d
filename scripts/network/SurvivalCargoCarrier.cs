using Godot;
using SkyBattle3D.Combat;
using SkyBattle3D.Flight;

namespace SkyBattle3D.Network;

internal sealed partial class SurvivalCargoCarrier : CharacterBody3D, ICombatActor
{
    internal SurvivalConvoyKind Kind { get; init; }
    public int ActorId => SurvivalProtocol.ConvoyActorId(Kind);
    public int TeamId => SurvivalProtocol.ConvoyTeam(Kind);
    public string DisplayName => SurvivalNpcModels.ConvoyName(Kind);
    public Vector3 CombatPosition => GlobalPosition;
    public Vector3 CombatVelocity => Velocity;
    public Basis CombatBasis => GlobalBasis;
    public CombatantState CombatState { get; } = new() { AircraftClass = AircraftClassId.Colossus };

    internal static readonly Vector3 TitanHull = new(206f, 186f, 620f);

    public override void _Ready()
    {
        if (Kind == SurvivalConvoyKind.Colossus)
            CarrierDefinition.AddCollision(this, allowFlightCollision: false);
        else
        {
            CollisionMask = 0;
            AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = TitanHull } });
        }
    }

    public void OnCombatDestroyed() => SetDeferred(CollisionObject3D.PropertyName.CollisionLayer, 0);
    public void OnCombatRespawned() { }
}
