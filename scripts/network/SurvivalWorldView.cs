using System;
using System.Collections.Generic;
using Godot;
using SkyBattle3D.Combat;

namespace SkyBattle3D.Network;

/// <summary>Displays Survival objectives and nearby energy clusters.</summary>
public partial class SurvivalWorldView : Node3D
{
    private const float ShipVisualRadius = 7000f;
    private sealed class PickupVisual(Node3D root, byte variant, Vector3 basePosition, float phase)
    {
        internal readonly Node3D Root = root;
        internal readonly byte Variant = variant;
        internal Vector3 BasePosition = basePosition;
        internal Vector3 RenderPosition = basePosition;
        internal readonly float Phase = phase;
    }

    private readonly Dictionary<int, PickupVisual> _pickups = new();
    private readonly HashSet<int> _visible = new();
    private readonly List<int> _removed = new();
    private readonly PackedScene?[] _energyScenes = new PackedScene?[SurvivalEnergyCatalog.Models.Count];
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
    private float _energyDiameter = 16f;
    private float _energySpinSpeed = 1.4f;
    private float _energyBobAmplitude = 2.2f;
    private float _energyGlow = 1.6f;
    private float _animClock;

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

        if (_pickups.Count > 0)
        {
            float dt = (float)delta;
            _animClock += dt;
            float follow = 1f - Mathf.Exp(-20f * dt);
            foreach (var entry in _pickups)
            {
                PickupVisual visual = entry.Value;
                if (!GodotObject.IsInstanceValid(visual.Root)) continue;
                if (_energySpinSpeed > 0f) visual.Root.RotateY(_energySpinSpeed * dt);
                float bob = _energyBobAmplitude > 0f
                    ? Mathf.Sin(_animClock * 2.2f + visual.Phase) * _energyBobAmplitude
                    : 0f;
                visual.RenderPosition = visual.RenderPosition.Lerp(visual.BasePosition, follow);
                visual.Root.GlobalPosition = visual.RenderPosition + new Vector3(0f, bob, 0f);
            }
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
            _energyDiameter = Math.Clamp((float)snapshot.EnergyDiameterMeters, 4f, 32f);
            _energySpinSpeed = snapshot.EnergySpinTenths / 10f;
            _energyBobAmplitude = snapshot.EnergyBobTenths / 10f;
            _energyGlow = Math.Clamp(snapshot.EnergyGlowTenths / 10f, 0.2f, 5f);

            foreach (var pickup in snapshot.Pickups)
            {
                _visible.Add(pickup.Id);
                if (_pickups.TryGetValue(pickup.Id, out var existing))
                {
                    if (existing.Variant == pickup.Variant)
                    {
                        existing.BasePosition = pickup.Position;
                        var info = SurvivalEnergyCatalog.GetByVariant(pickup.Variant);
                        existing.Root.Scale = Vector3.One * (_energyDiameter / info.BaseSize);
                        continue;
                    }
                    existing.Root.QueueFree();
                    _pickups.Remove(pickup.Id);
                }

                if (CreateEnergyNode(pickup.Variant, pickup.Position) is { } node)
                {
                    AddChild(node);
                    node.GlobalPosition = pickup.Position;
                    _pickups.Add(pickup.Id, new(node, pickup.Variant, pickup.Position, (pickup.Id * 0.73f) % Mathf.Tau));
                }
            }
        }

        _removed.Clear();
        foreach (var pickup in _pickups)
            if (!_visible.Contains(pickup.Key))
            {
                pickup.Value.Root.QueueFree();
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
                    view = new SurvivalCargoView { Kind = ship.Kind, Name = $"Convoy{ship.Kind}" };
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

    private Node3D? CreateEnergyNode(byte variant, Vector3 position)
    {
        var info = SurvivalEnergyCatalog.GetByVariant(variant);
        int index = variant < _energyScenes.Length ? variant : 0;
        _energyScenes[index] ??= ResourceLoader.Load<PackedScene>(info.ResourcePath);
        if (_energyScenes[index] is not { } scene) return null;
        if (scene.Instantiate() is not Node3D root) return null;
        root.Scale = Vector3.One * (_energyDiameter / info.BaseSize);
        root.Rotation = new Vector3(0f, (position.X + position.Z) * 0.01f, 0f);
        ConfigureEnergySubtree(root, _energyGlow);
        return root;
    }

    private static void ConfigureEnergySubtree(Node node, float glowMultiplier)
    {
        if (node is GeometryInstance3D geo)
        {
            geo.CastShadow = GeometryInstance3D.ShadowCastingSetting.Off;
            if (MathF.Abs(glowMultiplier - 1f) > 0.05f && geo is MeshInstance3D meshInstance && meshInstance.Mesh != null)
            {
                int surfaces = meshInstance.Mesh.GetSurfaceCount();
                for (int s = 0; s < surfaces; s++)
                {
                    if (meshInstance.GetActiveMaterial(s) is StandardMaterial3D mat && mat.EmissionEnabled)
                    {
                        var copy = (StandardMaterial3D)mat.Duplicate();
                        copy.EmissionEnergyMultiplier = Math.Clamp(mat.EmissionEnergyMultiplier * glowMultiplier, 0.2f, 16f);
                        meshInstance.SetSurfaceOverrideMaterial(s, copy);
                    }
                }
            }
        }
        else if (node is AnimationPlayer anim)
        {
            foreach (string name in anim.GetAnimationList())
            {
                if (anim.GetAnimation(name) is { } clip) clip.LoopMode = Animation.LoopModeEnum.Linear;
                anim.Play(name);
                break;
            }
        }
        foreach (Node child in node.GetChildren())
            ConfigureEnergySubtree(child, glowMultiplier);
    }
}
