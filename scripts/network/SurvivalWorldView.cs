using System.Collections.Generic;
using Godot;
using SkyBattle3D.Combat;
using SkyBattle3D.Flight;

namespace SkyBattle3D.Network;

/// <summary>Displays Survival objectives and nearby energy clusters.</summary>
public partial class SurvivalWorldView : Node3D, ICombatActor
{
    private readonly Dictionary<int, MeshInstance3D> _pickups = new();
    private readonly HashSet<int> _visible = new();
    private readonly List<int> _removed = new();
    private OnlineClientController? _client;
    private CombatSimulation? _combat;
    private SurvivalWorldSnapshot? _drawn;
    private SurvivalScoutSnapshot? _drawnScouts;
    private readonly RemoteAircraftProxy?[] _scoutProxies = new RemoteAircraftProxy?[SurvivalScoutProtocol.DroneCount];
    private Node3D? _ship;
    private readonly Node3D?[] _dockedEscorts = new Node3D?[CarrierDefinition.BayCount];
    private Mesh? _crystal;
    private StandardMaterial3D? _energyMaterial;
    private float _shipSampleAge;

    public int ActorId => SurvivalProtocol.ShipActorId;
    public int TeamId => SurvivalProtocol.CarrierTeamId;
    public string DisplayName => "Colossus";
    public Vector3 CombatPosition => _ship?.GlobalPosition ?? Vector3.Zero;
    public Vector3 CombatVelocity => _drawn?.Ship is { } ship ? ship.Velocity : Vector3.Zero;
    public Basis CombatBasis => _ship?.GlobalBasis ?? Basis.Identity;
    public CombatantState CombatState { get; } = new() { AircraftClass = AircraftClassId.Colossus };
    public void OnCombatDestroyed() { }
    public void OnCombatRespawned() { }

    public override void _Ready()
    {
        _client = GetNodeOrNull<OnlineClientController>("../OnlineClientController");
        _combat = GetNodeOrNull<CombatSimulation>("../CombatSimulation");
    }

    public override void _ExitTree()
    {
        _combat?.UnregisterActor(ActorId);
        foreach (var scout in _scoutProxies)
            if (scout != null) _combat?.UnregisterActor(scout.ActorId);
    }

    public override void _Process(double delta)
    {
        var scouts = _client?.LatestSurvivalScouts;
        if (!ReferenceEquals(_drawnScouts, scouts))
        {
            _drawnScouts = scouts;
            ApplyScouts(scouts);
        }

        SurvivalWorldSnapshot? snapshot = _client?.LatestSurvivalWorld;
        if (!ReferenceEquals(_drawn, snapshot))
        {
            _drawn = snapshot;
            ApplySnapshot(snapshot);
        }
        if (_ship is not { Visible: true } ship || snapshot?.Ship is not { } target) return;

        _shipSampleAge = Mathf.Min(_shipSampleAge + (float)delta, 0.35f);
        Vector3 expected = target.Position + CombatVelocity * _shipSampleAge;
        ship.GlobalPosition = ship.GlobalPosition.Lerp(expected, 1f - Mathf.Exp(-8f * (float)delta));
        ship.GlobalBasis = Basis.LookingAt(target.Velocity.Normalized());
    }

    private void ApplyScouts(SurvivalScoutSnapshot? snapshot)
    {
        int visible = 0;
        if (snapshot != null)
        {
            double now = Time.GetTicksUsec() / 1_000_000.0;
            foreach (ScoutDronePose drone in snapshot.Drones)
            {
                int actorId = SurvivalScoutProtocol.FirstActorId + drone.Index;
                visible |= 1 << drone.Index;
                if (_scoutProxies[drone.Index] is not { } proxy)
                {
                    proxy = new RemoteAircraftProxy { Name = $"ScoutDrone{actorId}" };
                    AddChild(proxy);
                    proxy.Initialize(-1, actorId, SurvivalScoutProtocol.TeamId, true, "Scout Drone X1", null,
                        SurvivalScoutProtocol.ModelPath);
                    proxy.CombatState.SpecOverride = SurvivalScoutDrone.Spec;
                    _combat?.RegisterActor(proxy);
                    _scoutProxies[drone.Index] = proxy;
                }
                proxy.PushSnapshot(snapshot.Tick, new ActorNetState
                {
                    ActorId = actorId, IsBot = true, IsAlive = true, Callsign = "Scout Drone X1",
                    Position = drone.Position, Rotation = drone.Rotation, Velocity = drone.Velocity, Health = drone.Health
                }, now, hasSyncedClass: true);
            }
        }

        for (int i = 0; i < _scoutProxies.Length; i++)
        {
            if (_scoutProxies[i] is not { } proxy || (visible & (1 << i)) != 0) continue;
            _combat?.UnregisterActor(proxy.ActorId);
            RemoveChild(proxy);
            proxy.QueueFree();
            _scoutProxies[i] = null;
        }
    }

    private void ApplySnapshot(SurvivalWorldSnapshot? snapshot)
    {
        _visible.Clear();
        if (snapshot != null)
        {
            _crystal ??= new SphereMesh { Radius = 5, Height = 20, RadialSegments = 8, Rings = 3 };
            _energyMaterial ??= Glow(new Color("66fff0"));
            foreach (var pickup in snapshot.Pickups)
            {
                _visible.Add(pickup.Id);
                if (_pickups.ContainsKey(pickup.Id)) continue;
                var crystal = new MeshInstance3D { Mesh = _crystal, MaterialOverride = _energyMaterial,
                    CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
                AddChild(crystal);
                crystal.GlobalPosition = pickup.Position;
                _pickups.Add(pickup.Id, crystal);
            }
        }

        _removed.Clear();
        foreach (var pickup in _pickups)
            if (!_visible.Contains(pickup.Key))
            {
                pickup.Value.QueueFree();
                _removed.Add(pickup.Key);
            }
        foreach (int id in _removed) _pickups.Remove(id);

        if (snapshot?.Ship is { } ship)
        {
            _ship ??= CreateShip();
            if (!_ship.Visible)
            {
                _ship.GlobalPosition = ship.Position;
                _ship.Show();
                _combat?.RegisterActor(this);
                CombatState.MaxHealth = ship.MaxHealth;
                CombatState.MaxShield = CombatState.Shield = 0f;
                CombatState.AllowAutoRespawn = false;
            }
            CombatState.Health = ship.Health;
            for (int bay = 0; bay < _dockedEscorts.Length; bay++)
                if (_dockedEscorts[bay] is { } fighter)
                    fighter.Visible = (ship.DockedEscorts & (1 << bay)) != 0;
            _shipSampleAge = 0;
        }
        else if (_ship is { Visible: true })
        {
            _ship.Hide();
            CombatState.IsAlive = false;
            _combat?.UnregisterActor(ActorId);
        }
    }

    private Node3D CreateShip()
    {
        Node3D ship = new() { Name = "SupplyShip", Visible = false };
        AddChild(ship);
        if (DisplayServer.GetName() == "headless") return ship;
        Node3D model = GD.Load<PackedScene>(CarrierDefinition.ModelPath).Instantiate<Node3D>();
        model.Scale = Vector3.One * CarrierDefinition.Scale;
        ship.AddChild(model);
        PackedScene fighterScene = GD.Load<PackedScene>(CarrierDefinition.DeckFighterPath);
        for (int bay = 0; bay < _dockedEscorts.Length; bay++)
        {
            Node3D fighter = fighterScene.Instantiate<Node3D>();
            fighter.Transform = CarrierDefinition.StarboardBayPose(bay);
            fighter.Scale = Vector3.One * CarrierDefinition.DeckFighterScale;
            ship.AddChild(fighter);
            _dockedEscorts[bay] = fighter;
        }
        return ship;
    }

    private static StandardMaterial3D Glow(Color color) =>
        new() { AlbedoColor = color, EmissionEnabled = true, Emission = color, EmissionEnergyMultiplier = 1.5f };
}
