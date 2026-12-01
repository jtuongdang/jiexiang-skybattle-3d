using System.Collections.Generic;
using Godot;
using SkyBattle3D.Combat;

namespace SkyBattle3D.Network;

/// <summary>Displays Survival objectives and nearby energy clusters.</summary>
public partial class SurvivalWorldView : Node3D
{
    private const float ShipVisualRadius = 7000f;
    private readonly Dictionary<int, MeshInstance3D> _pickups = new();
    private readonly HashSet<int> _visible = new();
    private readonly List<int> _removed = new();
    private OnlineClientController? _client;
    private CombatSimulation? _combat;
    private Node3D? _observer;
    private SurvivalWorldSnapshot? _drawn;
    private SurvivalScoutSnapshot? _drawnScouts;
    private SurvivalBotSnapshot? _drawnBots;
    private PackedScene? _botVisual;
    private readonly RemoteAircraftProxy?[] _botProxies = new RemoteAircraftProxy?[SurvivalBotProtocol.SlotCount];
    private readonly RemoteAircraftProxy?[] _scoutProxies = new RemoteAircraftProxy?[SurvivalScoutProtocol.DroneCount];
    private readonly SurvivalCargoView?[] _ships = new SurvivalCargoView?[SurvivalProtocol.ConvoyCount];
    private readonly SurvivalEscortModel[] _escortModels = new SurvivalEscortModel[SurvivalProtocol.ConvoyCount];
    private Mesh? _crystal;
    private StandardMaterial3D? _energyMaterial;

    public override void _Ready()
    {
        _client = GetNodeOrNull<OnlineClientController>("../OnlineClientController");
        _combat = GetNodeOrNull<CombatSimulation>("../CombatSimulation");
        _observer = GetNodeOrNull<Node3D>("../FalconX");
    }

    public override void _ExitTree()
    {
        foreach (var scout in _scoutProxies)
            if (scout != null) _combat?.UnregisterActor(scout.ActorId);
        foreach (var bot in _botProxies)
            if (bot != null) _combat?.UnregisterActor(bot.ActorId);
    }

    public override void _Process(double delta)
    {
        var bots = _client?.LatestSurvivalBots;
        if (!ReferenceEquals(_drawnBots, bots))
        {
            _drawnBots = bots;
            ApplyBots(bots);
        }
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
    }

    private void ApplyBots(SurvivalBotSnapshot? snapshot)
    {
        ulong visible = 0;
        if (snapshot != null)
        {
            double now = Time.GetTicksUsec() / 1_000_000.0;
            foreach (var bot in snapshot.Bots)
            {
                visible |= 1UL << bot.Index;
                int actorId = SurvivalBotProtocol.FirstActorId + bot.Index;
                string callsign = SurvivalBotProtocol.Callsign(bot.Level, bot.Skin);
                if (_botProxies[bot.Index] is not { } proxy)
                {
                    proxy = new RemoteAircraftProxy { Name = $"AIPilot_{actorId}" };
                    AddChild(proxy);
                    _botVisual ??= GD.Load<PackedScene>("res://scenes/aircraft/FalconXVisual.tscn");
                    proxy.Initialize(-1, actorId, SurvivalBotProtocol.TeamId, true, callsign, _botVisual);
                    _combat?.RegisterActor(proxy);
                    _botProxies[bot.Index] = proxy;
                }
                var skin = SurvivalBotProtocol.Aircraft(bot.Skin);
                if (proxy.AppearanceClass != skin) proxy.SetCosmeticAppearance(skin);
                proxy.CombatState.MaxHealth = bot.MaxHealth;
                proxy.CombatState.MaxShield = bot.MaxShield;
                proxy.PushSnapshot(snapshot.Tick, new ActorNetState
                {
                    ActorId = actorId, IsBot = true, IsAlive = true, Callsign = callsign, Position = bot.Position,
                    Rotation = bot.Rotation, Velocity = bot.Velocity, Health = bot.Health, Shield = bot.Shield,
                }, now, hasSyncedClass: true);
            }
        }
        for (int i = 0; i < _botProxies.Length; i++)
        {
            if (_botProxies[i] is not { } proxy || (visible & (1UL << i)) != 0) continue;
            _combat?.UnregisterActor(proxy.ActorId);
            RemoveChild(proxy);
            proxy.QueueFree();
            _botProxies[i] = null;
        }
    }

    private void ApplyScouts(SurvivalScoutSnapshot? snapshot)
    {
        ulong visible = 0;
        if (snapshot != null)
        {
            double now = Time.GetTicksUsec() / 1_000_000.0;
            foreach (ScoutDronePose drone in snapshot.Drones)
            {
                int actorId = SurvivalScoutProtocol.FirstActorId + drone.Index;
                visible |= 1UL << drone.Index;
                if (_scoutProxies[drone.Index] is not { } proxy)
                {
                    proxy = new RemoteAircraftProxy { Name = $"ScoutDrone{actorId}" };
                    AddChild(proxy);
                    proxy.Initialize(-1, actorId, SurvivalScoutProtocol.TeamId, true, SurvivalNpcModels.DroneName(drone.Kind), null,
                        SurvivalNpcModels.DronePath(drone.Kind));
                    proxy.CombatState.SpecOverride = SurvivalScoutDrone.CreateSpec(new SurvivalDroneTuning { Health = drone.MaxHealth });
                    _combat?.RegisterActor(proxy);
                    _scoutProxies[drone.Index] = proxy;
                }
                proxy.PushSnapshot(snapshot.Tick, new ActorNetState
                {
                    ActorId = actorId, IsBot = true, IsAlive = true, Callsign = SurvivalNpcModels.DroneName(drone.Kind),
                    Position = drone.Position, Rotation = drone.Rotation, Velocity = drone.Velocity, Health = drone.Health
                }, now, hasSyncedClass: true);
            }
        }

        for (int i = 0; i < _scoutProxies.Length; i++)
        {
            if (_scoutProxies[i] is not { } proxy || (visible & (1UL << i)) != 0) continue;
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

        int visibleShips = 0;
        if (snapshot != null)
        {
            foreach (var ship in snapshot.Ships)
            {
                int index = (int)ship.Kind;
                if (_observer is { } observer &&
                    observer.GlobalPosition.DistanceSquaredTo(ship.Position) > ShipVisualRadius * ShipVisualRadius) continue;
                visibleShips |= 1 << index;
                if (_ships[index] is { } outdated && _escortModels[index] != ship.EscortModel)
                {
                    outdated.SetInactive();
                    RemoveChild(outdated);
                    outdated.QueueFree();
                    _ships[index] = null;
                }
                if (_ships[index] is not { } view)
                {
                    view = new SurvivalCargoView { Kind = ship.Kind,
                        Name = ship.Kind == SurvivalConvoyKind.Colossus ? "SupplyShip" : "TitanFreighter" };
                    AddChild(view);
                    view.Initialize(_combat, ship.EscortModel);
                    _ships[index] = view;
                    _escortModels[index] = ship.EscortModel;
                }
                view.Apply(ship);
            }
        }

        for (int i = 0; i < _ships.Length; i++)
            if ((visibleShips & (1 << i)) == 0) _ships[i]?.SetInactive();
    }

    private static StandardMaterial3D Glow(Color color) =>
        new() { AlbedoColor = color, EmissionEnabled = true, Emission = color, EmissionEnergyMultiplier = 1.5f };
}
