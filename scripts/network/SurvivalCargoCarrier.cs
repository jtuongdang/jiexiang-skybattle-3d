using Godot;
using SkyBattle3D.Combat;
using SkyBattle3D.Flight;

namespace SkyBattle3D.Network;

internal sealed partial class SurvivalCargoCarrier : CharacterBody3D, ICombatActor
{
    public int ActorId => SurvivalProtocol.ShipActorId;
    public int TeamId => SurvivalProtocol.CarrierTeamId;
    public string DisplayName => "Colossus";
    public Vector3 CombatPosition => GlobalPosition;
    public Vector3 CombatVelocity => Velocity;
    public Basis CombatBasis => GlobalBasis;
    public CombatantState CombatState { get; } = new() { AircraftClass = AircraftClassId.Colossus };

    public override void _Ready() => CarrierDefinition.AddCollision(this, allowFlightCollision: false);

    public void OnCombatDestroyed() => SetDeferred(CollisionObject3D.PropertyName.CollisionLayer, 0);
    public void OnCombatRespawned() { }
}
