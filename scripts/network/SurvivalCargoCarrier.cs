using Godot;
using SkyBattle3D.Combat;
using SkyBattle3D.Flight;

namespace SkyBattle3D.Network;

internal sealed partial class SurvivalCargoCarrier : CharacterBody3D, ICombatActor
{
    internal SurvivalConvoyKind Kind { get; init; }
    public int ActorId => SurvivalProtocol.ConvoyActorId(Kind);
    public int TeamId => SurvivalProtocol.ConvoyTeam(Kind);
    public string DisplayName { get; internal set; } = string.Empty;
    public Vector3 CombatPosition => GlobalPosition;
    public Vector3 CombatVelocity => Velocity;
    public Basis CombatBasis => GlobalBasis;
    public CombatantState CombatState { get; } = new() { AircraftClass = AircraftClassId.Colossus };

    internal static Vector3 HullSize(SurvivalConvoyKind kind) => kind == SurvivalConvoyKind.HemoEc01
        ? new(344f, 230f, 900f) : new(207f, 189f, 620f);

    public override void _Ready()
    {
        if (Kind == SurvivalConvoyKind.Colossus)
            CarrierDefinition.AddCollision(this, allowFlightCollision: false);
        else
        {
            CollisionMask = 0;
            AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = HullSize(Kind) } });
        }
    }

    public void OnCombatDestroyed() => SetDeferred(CollisionObject3D.PropertyName.CollisionLayer, 0);
    public void OnCombatRespawned() { }
}
