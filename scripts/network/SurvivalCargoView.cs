using Godot;
using SkyBattle3D.Combat;
using SkyBattle3D.Flight;

namespace SkyBattle3D.Network;

internal sealed partial class SurvivalCargoView : Node3D, ICombatActor
{
    private readonly Node3D?[] _escorts = new Node3D?[SurvivalTuning.MaxEscortsPerConvoy];
    private SurvivalShipSnapshot _sample;
    private float _sampleAge;
    private CombatSimulation? _combat;
    private bool _registered;

    internal SurvivalConvoyKind Kind { get; init; }
    public int ActorId => SurvivalProtocol.ConvoyActorId(Kind);
    public int TeamId => SurvivalProtocol.ConvoyTeam(Kind);
    public string DisplayName => SurvivalNpcModels.ConvoyName(Kind);
    public Vector3 CombatPosition => GlobalPosition;
    public Vector3 CombatVelocity => _sample.Velocity;
    public Basis CombatBasis => GlobalBasis;
    public CombatantState CombatState { get; } = new() { AircraftClass = AircraftClassId.Colossus };

    internal void Initialize(CombatSimulation? combat, SurvivalEscortModel model)
    {
        _combat = combat;
        Hide();
        if (DisplayServer.GetName() == "headless") return;
        bool colossus = Kind == SurvivalConvoyKind.Colossus;
        string path = colossus ? CarrierDefinition.ModelPath : SurvivalNpcModels.TitanFreighterPath;
        var hull = GD.Load<PackedScene>(path).Instantiate<Node3D>();
        hull.Scale = Vector3.One * (colossus ? CarrierDefinition.Scale : 1f);
        AddChild(hull);
        var visual = SurvivalNpcModels.EscortVisual(model);
        PackedScene fighter = GD.Load<PackedScene>(visual.Path);
        for (int bay = 0; bay < _escorts.Length; bay++)
        {
            Node3D parked = fighter.Instantiate<Node3D>();
            parked.Transform = SurvivalNpcModels.Berth(Kind, bay);
            parked.Scale = Vector3.One * visual.Scale;
            AddChild(parked);
            _escorts[bay] = parked;
        }
    }

    internal void Apply(SurvivalShipSnapshot ship)
    {
        _sample = ship;
        _sampleAge = 0;
        if (!_registered)
        {
            GlobalPosition = ship.Position;
            if (ship.Velocity.LengthSquared() > .01f) GlobalBasis = Basis.LookingAt(ship.Velocity.Normalized());
            _combat?.RegisterActor(this);
            _registered = true;
            CombatState.AllowAutoRespawn = false;
            Show();
        }
        CombatState.MaxHealth = ship.MaxHealth;
        CombatState.Health = ship.Health;
        CombatState.MaxShield = ship.MaxShield;
        CombatState.Shield = ship.Shield;
        for (int bay = 0; bay < _escorts.Length; bay++)
            if (_escorts[bay] is { } escorted)
                escorted.Visible = (ship.DockedEscorts & (1 << bay)) != 0;
    }

    internal void SetInactive()
    {
        if (!_registered) return;
        _registered = false;
        CombatState.IsAlive = false;
        _combat?.UnregisterActor(ActorId);
        Hide();
    }

    public override void _Process(double delta)
    {
        if (!_registered) return;
        _sampleAge = Mathf.Min(_sampleAge + (float)delta, .35f);
        Vector3 expected = _sample.Position + _sample.Velocity * _sampleAge;
        GlobalPosition = GlobalPosition.Lerp(expected, 1f - Mathf.Exp(-8f * (float)delta));
        if (_sample.Velocity.LengthSquared() > .01f) GlobalBasis = Basis.LookingAt(_sample.Velocity.Normalized());
    }

    public override void _ExitTree() => SetInactive();
    public void OnCombatDestroyed() => SetInactive();
    public void OnCombatRespawned() { }
}
