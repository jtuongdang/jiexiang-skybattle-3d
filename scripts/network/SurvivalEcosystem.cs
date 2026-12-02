using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Godot;
using SkyBattle3D.Combat;
using SkyBattle3D.World;

namespace SkyBattle3D.Network;

/// <summary>Owns the resources and progression of one server-authoritative Survival world.</summary>
internal sealed class SurvivalEcosystem : IDisposable
{
    private const float AttractionSeconds = 0.55f;
    private const float PickupInterest = 2000f;
    private const int MaxWorldPickups = 192;
    private readonly SurvivalTuning _tuning;
    private readonly CombatSimulation _combat;
    private readonly SurvivalRules _rules;
    private readonly SurvivalScoutFlocks _scouts;
    private readonly SurvivalBotDirector _bots;
    private readonly ServerPlayerAircraft[] _connectedPilots = new ServerPlayerAircraft[SurvivalProtocol.MaxPilots];
    private readonly Random _random;
    private readonly Dictionary<int, Pilot> _pilots = new();
    private readonly List<Pickup> _pickups = new(MaxWorldPickups);
    private readonly List<NearbyPickup> _nearby = new(MaxWorldPickups);
    private readonly List<SurvivalBountySnapshot> _bounties = new(SurvivalProtocol.MaxPilots);
    private readonly Collector[] _collectors = new Collector[SurvivalProtocol.MaxPilots];
    private readonly SpatialBuckets<int> _availablePickups = new(320f);
    private readonly List<int> _pickupCandidates = new();
    private readonly Pilot?[] _pickupWinners = new Pilot?[MaxWorldPickups];
    private readonly float[] _pickupEntryTimes = new float[MaxWorldPickups];
    private sealed class CargoRoute(SurvivalConvoyKind kind, SurvivalConvoyTuning tuning)
    {
        internal readonly SurvivalConvoyKind Kind = kind;
        internal readonly SurvivalConvoyTuning LegacyTuning = tuning;
        internal SurvivalConvoyTuning Tuning = tuning;
        internal double NextSpawn = tuning.InitialDelaySeconds;
        internal SurvivalMapFleetSetting? MapSetting;
        internal bool SpawnRequested;
        internal SurvivalCargoCarrier? Body;
        internal SurvivalCargoCarrier? Live => Body is { CombatState.IsAlive: true } ? Body : null;
    }

    private readonly CargoRoute[] _routes;
    private readonly SurvivalShipSnapshot[] _ships = new SurvivalShipSnapshot[SurvivalProtocol.ConvoyCount];
    private int _shipCount;
    private int _nextPickupId;
    private double _clock;
    private double _nextFarm;
    private Task<PublishedWarshipConvoys?>? _warshipRequest;
    private PublishedWarshipConvoys? _publishedWarships;
    private double _nextWarshipCheck;
    private SurvivalEnergyPlan _energyPlan = SurvivalEnergyPlan.Default;
    private long _lastRecallSequence;
    private string? _energyRevision;
    private bool _awaitingInitialWarships = true;
    private readonly bool _readPublishedWarships = !BackendEconomyClient.IsBackendDisabledByCli();

    internal SurvivalCargoCarrier? LiveCarrier(int index) => _routes[index].Live;
    internal SurvivalEscortTuning Escort(int index) => _routes[index].Tuning.Escort;
    internal int ActiveBotCount => _bots.ActiveCount;
    private SurvivalMapControl? _map;
    private SurvivalMapEvent? _mapEvent;
    private string? _appliedRevision;
    private double _nextMapStatus;
    private double _nextMapCheck;

    internal SurvivalMapEvent? MapEvent => _mapEvent;

    internal void EnableMapControl(string directory)
    {
        _map = new SurvivalMapControl(directory);
        _map.Start();
    }

    private sealed class Pilot(ServerPlayerAircraft body)
    {
        internal ServerPlayerAircraft Body { get; } = body;
        internal Vector3 Previous = body.CombatPosition;
        internal bool CanCollect;
        internal bool Connected = true;
        internal uint CollectionGeneration;
        internal int Energy;
        internal byte Tier = 1;
    }

    private readonly record struct Pickup(SurvivalPickupSnapshot Data, double ExpiresAt, bool Natural,
        PickupAttraction? Attraction = null);
    private readonly record struct PickupAttraction(Pilot Target, uint Generation, Vector3 Origin, double StartedAt);
    private readonly record struct NearbyPickup(SurvivalPickupSnapshot Data, float DistanceSquared);

    private readonly struct Collector(Pilot pilot, Vector3 current, float pickupRadius)
    {
        internal Pilot Pilot { get; } = pilot;
        private readonly Vector3 _from = pilot.Previous;
        private readonly Vector3 _to = current;
        private readonly float _radius = pickupRadius;
        internal readonly Vector3 Min = pilot.Previous.Min(current) - Vector3.One * pickupRadius;
        internal readonly Vector3 Max = pilot.Previous.Max(current) + Vector3.One * pickupRadius;

        internal float ContactFraction(Vector3 point)
        {
            if (point.X < Min.X || point.Y < Min.Y || point.Z < Min.Z ||
                point.X > Max.X || point.Y > Max.Y || point.Z > Max.Z)
                return float.PositiveInfinity;

            return SurvivalRules.ContactFraction(_from, _to, point, _radius);
        }
    }

    internal SurvivalEcosystem(CombatSimulation combat, SurvivalTuning tuning, Random? random = null)
    {
        _combat = combat;
        _tuning = tuning;
        _rules = SurvivalRules.P0(tuning);
        _scouts = new(combat, tuning,
            actorId => _pilots.TryGetValue(actorId, out var pilot) && pilot.Connected ? pilot.Body : null);
        _bots = new(combat);
        _routes = new CargoRoute[SurvivalProtocol.ConvoyCount];
        for (int i = 0; i < _routes.Length; i++)
        {
            var kind = (SurvivalConvoyKind)i;
            _routes[i] = new(kind, tuning.Convoy(kind));
        }
        _random = random ?? new Random();
    }

    internal void AddPilot(ServerPlayerAircraft body) => _pilots.Add(body.ActorId, new Pilot(body));
    internal void SetConnected(int actorId, bool connected)
    {
        if (_pilots.TryGetValue(actorId, out var pilot))
        {
            if (pilot.Connected != connected) pilot.CollectionGeneration++;
            pilot.Connected = connected;
            pilot.CanCollect = false;
            if (!connected) _scouts.ForgetPilot(actorId);
        }
    }

    internal void RemovePilot(int actorId)
    {
        _scouts.ForgetPilot(actorId);
        if (!_pilots.Remove(actorId, out var pilot)) return;
        pilot.Connected = false;
        if (pilot.Energy != 0 && pilot.Body.CombatState.IsAlive)
            Scatter(pilot.Body.CombatPosition, DropValue(pilot), 8);
    }

    internal Transform3D FindSpawn(ServerPlayerAircraft body) => FindSpawn(body.SlotIndex, body);

    internal Transform3D FindSpawn(int slot, ServerPlayerAircraft? body = null)
    {
        Vector3 best = SurvivalProtocol.SectorCenter;
        float safest = -1f;
        for (int n = 0; n < 12; n++)
        {
            Vector3 candidate = SectorPoint((float)_random.NextDouble() * Mathf.Tau, 3300f,
                SurvivalProtocol.SectorCenter.Y + 80f + (slot % 3) * 65f);
            float nearest = float.PositiveInfinity;
            foreach (Pilot other in _pilots.Values)
                if (other.Body != body && other.Body.CombatState.IsAlive)
                    nearest = Mathf.Min(nearest, candidate.DistanceSquaredTo(other.Body.CombatPosition));
            if (nearest <= safest) continue;
            best = candidate;
            safest = nearest;
        }
        return new(Basis.LookingAt((SurvivalProtocol.SectorCenter - best).Slide(Vector3.Up).Normalized()), best);
    }

    internal void OnDestroyed(int actorId, Vector3 position)
    {
        int cargoIndex = actorId - SurvivalProtocol.ConvoyActorId(SurvivalConvoyKind.Colossus);
        if (cargoIndex >= 0 && cargoIndex < _routes.Length)
        {
            var route = _routes[cargoIndex];
            Scatter(position, route.Tuning.Reward, 12);
            route.NextSpawn = _clock + route.Tuning.RespawnSeconds;
            return;
        }

        if (SurvivalScoutProtocol.OwnsActor(actorId))
        {
            Scatter(position, _scouts.RewardForActor(actorId), 1, scatterRadius: 18f);
            return;
        }

        if (!_pilots.TryGetValue(actorId, out var pilot)) return;
        int reward = DropValue(pilot);
        pilot.Energy = 0;
        pilot.Tier = 1;
        pilot.CanCollect = false;
        pilot.CollectionGeneration++;
        pilot.Body.SetSurvivalLevel(1);
        Scatter(position, reward, 8);
    }

    internal void Step(float dt, int capacity, int reconnecting, int connecting)
    {
        _clock += dt;
        RefreshPublishedWarships();
        RefreshMapEvent();
        MaintainResources(dt);
        int collectorCount = 0;
        foreach (Pilot pilot in _pilots.Values)
        {
            var body = pilot.Body;
            Vector3 current = body.CombatPosition;
            if (body.CombatState.IsAlive && SurvivalProtocol.DistanceToBoundary(current) < 0)
                _combat.ApplyDamageToActor(-1, body, 10_000f, WeaponKind.Environment, current);

            bool ready = pilot.Connected && body.CombatState.IsAlive;
            if (ready && pilot.CanCollect && body.CombatState.InvulnerableTimer <= 0f)
                _collectors[collectorCount++] = new Collector(pilot, current, _energyPlan.PickupRadius);

            pilot.Previous = current;
            pilot.CanCollect = ready;
        }

        for (int i = _pickups.Count - 1; i >= 0; i--)
        {
            Pickup pickup = _pickups[i];
            if (pickup.Attraction is { } pull)
            {
                Pilot target = pull.Target;
                if (target.Connected && target.CollectionGeneration == pull.Generation &&
                    target.Body.CombatState is { IsAlive: true, InvulnerableTimer: <= 0f })
                {
                    float progress = (float)((_clock - pull.StartedAt) / AttractionSeconds);
                    if (progress >= 1f)
                    {
                        target.Energy = Math.Min(SurvivalRules.EnergyCap, target.Energy + pickup.Data.Energy);
                        _pickups.RemoveAt(i);
                    }
                    else
                    {
                        float remaining = 1f - progress;
                        Vector3 position = pull.Origin.Lerp(target.Body.CombatPosition, 1f - remaining * remaining);
                        _pickups[i] = pickup with { Data = pickup.Data with { Position = position } };
                    }
                    continue;
                }

                pickup = pickup with { Attraction = null, Data = pickup.Data with { Position = pull.Origin } };
                _pickups[i] = pickup;
            }

            if (_clock >= pickup.ExpiresAt) _pickups.RemoveAt(i);
        }

        if (collectorCount > 0) FindAttractions(collectorCount);
        Array.Clear(_collectors, 0, collectorCount);
        PublishMapStatus(capacity, reconnecting, connecting);
    }

    private void FindAttractions(int collectorCount)
    {
        _availablePickups.Reset();
        for (int i = 0; i < _pickups.Count; i++)
            if (_pickups[i].Attraction == null) _availablePickups.Add(i, _pickups[i].Data.Position);
        Array.Fill(_pickupEntryTimes, float.PositiveInfinity, 0, _pickups.Count);

        for (int j = 0; j < collectorCount; j++)
        {
            ref readonly Collector collector = ref _collectors[j];
            _availablePickups.Collect(collector.Min, collector.Max, _pickupCandidates);
            foreach (int candidate in _pickupCandidates)
            {
                int index = _availablePickups[candidate];
                Pickup pickup = _pickups[index];
                float time = collector.ContactFraction(pickup.Data.Position);
                Pilot pilot = collector.Pilot;
                float first = _pickupEntryTimes[index];
                if (!float.IsFinite(time) || time > first || (time == first &&
                    _pickupWinners[index] is { } winner && pilot.Body.ActorId > winner.Body.ActorId)) continue;
                _pickupWinners[index] = pilot;
                _pickupEntryTimes[index] = time;
            }
        }

        for (int i = 0; i < _pickups.Count; i++)
        {
            if (_pickupWinners[i] is not { } winner) continue;
            Pickup pickup = _pickups[i];
            _pickups[i] = pickup with { Attraction = new(winner, winner.CollectionGeneration, pickup.Data.Position, _clock) };
            _pickupWinners[i] = null;
        }
    }

    internal byte TierCount => _rules.TierCount;
    internal byte TierFor(int actorId) => _rules.TierAtEnergy(_pilots[actorId].Energy);
    internal byte AppliedTierFor(int actorId) => _pilots[actorId].Tier;
    internal void SetPilotTier(int actorId, byte tier) => _pilots[actorId].Tier = tier;
    internal void NoteScoutAttack(DamageEvent damage) => _scouts.NoteAttack(damage, _clock);
    internal byte[] ScoutSnapshot(uint tick, Vector3 observer) => _scouts.Snapshot(tick, observer);
    internal byte[] BotSnapshot(uint tick, Vector3 observer) => _bots.Snapshot(tick, observer);
    internal void NoteBotAttack(DamageEvent damage)
    {
        int reward = _bots.NoteAttack(damage);
        if (reward > 0) Scatter(damage.HitPoint, reward, 3, scatterRadius: 35f);
    }

    internal void UpdateShipSnapshots(ReadOnlySpan<byte> dockedEscorts)
    {
        _shipCount = 0;
        for (int i = 0; i < _routes.Length; i++)
        {
            var route = _routes[i];
            if (route.Live is not { } ship) continue;
            _ships[_shipCount++] = new(route.Kind, ship.CombatPosition, ship.CombatVelocity,
                (ushort)Mathf.Ceil(ship.CombatState.Health), (ushort)route.Tuning.Health,
                (ushort)Mathf.Ceil(ship.CombatState.Shield), (ushort)route.Tuning.Shield, (ushort)route.Tuning.Reward,
                dockedEscorts[i], route.Tuning.Escort.Model, ship.DisplayName);
        }
    }

    internal SurvivalWorldSnapshot Snapshot(uint tick, ServerPlayerAircraft observer, int connectedCount)
    {
        Pilot self = _pilots[observer.ActorId];
        _nearby.Clear();
        Vector3 origin = observer.CombatPosition;
        foreach (Pickup pickup in _pickups)
        {
            float distanceSquared = origin.DistanceSquaredTo(pickup.Data.Position);
            if (distanceSquared <= PickupInterest * PickupInterest)
                _nearby.Add(new(pickup.Data, distanceSquared));
        }
        _nearby.Sort(static (a, b) => a.DistanceSquared.CompareTo(b.DistanceSquared));
        int pickupCount = Math.Min(_nearby.Count, SurvivalProtocol.MaxPickups);
        var nearby = pickupCount == 0 ? Array.Empty<SurvivalPickupSnapshot>() : new SurvivalPickupSnapshot[pickupCount];
        for (int i = 0; i < pickupCount; i++) nearby[i] = _nearby[i].Data;

        _bounties.Clear();
        foreach (Pilot pilot in _pilots.Values)
        {
            if (pilot == self || !pilot.Body.CombatState.IsAlive || _rules.Get(pilot.Tier).Bounty is not > 0) continue;
            Vector3 p = pilot.Body.CombatPosition;
            Vector3 sector = new(Mathf.Round(p.X / 1000f) * 1000f, SurvivalProtocol.SectorCenter.Y,
                Mathf.Round(p.Z / 1000f) * 1000f);
            _bounties.Add(new(pilot.Body.ActorId, sector, pilot.Tier,
                (ushort)Math.Min(ushort.MaxValue, DropValue(pilot))));
        }

        return new(tick, self.Tier, _rules.TierCount, (ushort)self.Energy, _rules.NextThreshold(self.Tier),
            (byte)connectedCount, _ships.AsSpan(0, _shipCount).ToArray(), nearby, _bounties.ToArray(),
            (byte)Math.Clamp((int)MathF.Round(_energyPlan.TargetDiameterMeters), 4, 32),
            (byte)Math.Clamp((int)MathF.Round(_energyPlan.SpinSpeed * 10f), 0, 60),
            (byte)Math.Clamp((int)MathF.Round(_energyPlan.BobAmplitude * 10f), 0, 100),
            (byte)Math.Clamp((int)MathF.Round(_energyPlan.GlowMultiplier * 10f), 2, 50),
            (ushort)Math.Clamp((int)MathF.Round(SurvivalProtocol.SectorRadius),
                (int)SurvivalMapLayout.MinSectorRadius, (int)SurvivalMapLayout.MaxSectorRadius));
    }

    public void Dispose()
    {
        _map?.Dispose();
        _scouts.Dispose();
        _bots.Dispose();
        foreach (var route in _routes) _combat.UnregisterActor(SurvivalProtocol.ConvoyActorId(route.Kind));
    }

    private void MaintainResources(float dt)
    {
        int connected = 0;
        foreach (Pilot pilot in _pilots.Values)
            if (pilot.Connected) _connectedPilots[connected++] = pilot.Body;
        _scouts.Step(dt, _clock, connected > 0);
        var botPlan = _map == null ? SurvivalBotPlan.Default : _map.Bots;
        if (botPlan != null) _bots.Use(botPlan);
        _bots.Step(dt, _connectedPilots.AsSpan(0, connected));
        _bots.StepFlight(dt);
        Array.Clear(_connectedPilots, 0, connected);

        var energyPlan = _map?.Energy ?? SurvivalEnergyPlan.Default;
        _energyPlan = energyPlan;
        if (energyPlan.RecallSequence > _lastRecallSequence)
        {
            _lastRecallSequence = energyPlan.RecallSequence;
            _pickups.Clear();
        }
        if (energyPlan.Revision != _energyRevision)
        {
            _energyRevision = energyPlan.Revision;
            for (int i = 0; i < _pickups.Count; i++)
            {
                Pickup existing = _pickups[i];
                byte variant = SurvivalEnergyCatalog.ResolveVariant(
                    existing.Natural ? energyPlan.NaturalModelId : energyPlan.DropModelId, existing.Data.Id);
                if (existing.Data.Variant != variant)
                    _pickups[i] = existing with { Data = existing.Data with { Variant = variant } };
            }
        }

        if (_clock >= _nextFarm)
        {
            if (energyPlan.Enabled)
            {
                int natural = 0;
                foreach (Pickup pickup in _pickups)
                    if (pickup.Natural) natural++;
                int target = energyPlan.NaturalClusters + connected * energyPlan.NaturalClustersPerPilot;
                int missing = Math.Min(target - natural, 12);
                for (int n = 0; n < missing && _pickups.Count < MaxWorldPickups - 32; n++)
                {
                    int district = _random.Next(4);
                    var zone = SurvivalMapLayout.DispatchZones[district <= 1 ? 0 : district - 1];
                    float radius = Mathf.Sqrt((float)_random.NextDouble()) * (district <= 1 ? 5000f : 2900f);
                    float angle = (float)_random.NextDouble() * Mathf.Tau;
                    Vector3 point = new(zone.Center.X + Mathf.Cos(angle) * radius, SurvivalProtocol.SectorCenter.Y + 100f,
                        zone.Center.Z + Mathf.Sin(angle) * radius);
                    AddPickup(point, energyPlan.NaturalEnergy, energyPlan.PickupLifetimeSeconds, natural: true);
                }
            }
            _nextFarm = _clock + energyPlan.NaturalIntervalSeconds;
        }

        foreach (var route in _routes)
        {
            var next = NextConvoyTuning(route);
            if (!(route.MapSetting?.Enabled ?? next.Enabled))
            {
                route.SpawnRequested = false;
                if (route.Live is { } removed)
                {
                    _combat.UnregisterActor(removed.ActorId);
                    removed.CombatState.IsAlive = false;
                    removed.CollisionLayer = 0;
                    route.NextSpawn = _clock;
                }
                continue;
            }
            if (route.Live is { } carrier)
            {
                MoveShip(route, carrier, dt);
                continue;
            }
            double nextSpawn = route.Body == null ? next.InitialDelaySeconds : route.NextSpawn;
            if (!_awaitingInitialWarships && (route.SpawnRequested || _clock >= nextSpawn && connected > 0))
            {
                route.SpawnRequested = false;
                route.Tuning = next;
                SpawnShip(route);
            }
        }
    }

    private SurvivalConvoyTuning NextConvoyTuning(CargoRoute route) =>
        _publishedWarships?.Get(route.Kind) ?? route.LegacyTuning;

    private bool CanDispatch(CargoRoute route) => route.MapSetting?.Enabled ?? NextConvoyTuning(route).Enabled;

    private void RefreshPublishedWarships()
    {
        if (!_readPublishedWarships)
        {
            _awaitingInitialWarships = false;
            return;
        }
        if (_warshipRequest is { IsCompleted: true } request)
        {
            _warshipRequest = null;
            _awaitingInitialWarships = false;
            if (request.IsCompletedSuccessfully && request.Result is { } balance && balance.Version != _publishedWarships?.Version)
            {
                _publishedWarships = balance;
                GD.Print($"[SURVIVAL WARSHIPS] v{balance.Version} ready for subsequent spawns.");
            }
        }
        if (_warshipRequest != null || _clock < _nextWarshipCheck) return;
        _nextWarshipCheck = _clock + 5;
        _warshipRequest = BackendEconomyClient.FetchPublishedWarshipsAsync();
    }

    private void SpawnShip(CargoRoute route)
    {
        if (route.Body == null)
        {
            route.Body = new SurvivalCargoCarrier { Name = $"SurvivalConvoy{route.Kind}", Kind = route.Kind };
            _combat.GetParent().AddChild(route.Body);
        }
        var carrier = route.Body;
        carrier.DisplayName = route.Tuning.DisplayName(route.Kind);
        MoveShip(route, carrier, 0);
        _combat.RegisterActor(carrier);
        var state = carrier.CombatState;
        state.AllowAutoRespawn = false;
        state.InvulnerableTimer = 0;
        state.MaxHealth = state.Health = route.Tuning.Health;
        state.MaxShield = state.Shield = route.Tuning.Shield;
        carrier.CollisionLayer = 4;
    }

    private void MoveShip(CargoRoute route, SurvivalCargoCarrier carrier, float dt)
    {
        var home = route.Tuning.PatrolCenter ?? SurvivalMapLayout.PatrolCenter(route.Kind);
        Vector3 center = new(home.X, SurvivalProtocol.SectorCenter.Y + 65f + (int)route.Kind * 210f, home.Z);
        float radius = route.Tuning.PatrolRadius;
        if (_mapEvent is { } raid && raid.Convoy == route.Kind)
        {
            center = new Vector3(raid.Focus.X, center.Y, raid.Focus.Z);
            radius = SurvivalMapLayout.EventOrbit;
        }
        float speed = route.Tuning.Speed;
        if (dt == 0)
        {
            float angle = (float)_random.NextDouble() * Mathf.Tau;
            carrier.GlobalPosition = center + new Vector3(Mathf.Cos(angle), 0, Mathf.Sin(angle)) * radius;
            carrier.Velocity = new Vector3(-Mathf.Sin(angle), 0, Mathf.Cos(angle)) * speed;
        }
        else
        {
            Vector3 offset = carrier.GlobalPosition - center;
            float distance = offset.Length();
            Vector3 outward = distance > 1f ? offset / distance : Vector3.Right;
            Vector3 tangent = new(-outward.Z, 0f, outward.X);
            float correction = Mathf.Clamp((distance - radius) * 1.2f, -speed, speed);
            Vector3 desired = tangent * Mathf.Sqrt(Mathf.Max(0, speed * speed - correction * correction)) - outward * correction;
            float currentHeading = Mathf.Atan2(carrier.Velocity.Z, carrier.Velocity.X);
            float desiredHeading = Mathf.Atan2(desired.Z, desired.X);
            float heading = Mathf.RotateToward(currentHeading, desiredHeading, Mathf.DegToRad(23f) * dt);
            carrier.Velocity = new Vector3(Mathf.Cos(heading), 0, Mathf.Sin(heading)) * speed;
            carrier.GlobalPosition += carrier.Velocity * dt;
        }
        carrier.GlobalBasis = Basis.LookingAt(carrier.Velocity.Normalized());
    }

    private void RefreshMapEvent()
    {
        if (_map == null || _clock < _nextMapCheck) return;
        _nextMapCheck = _clock + .25;
        var order = _map.Order;
        if (order?.Revision != _appliedRevision)
        {
            if (order?.SectorRadiusMeters is { } radius)
                SurvivalProtocol.SetActiveSectorRadius(radius);
            foreach (var route in _routes)
            {
                var setting = Array.Find(order?.Fleet ?? [], setting => setting.Kind == route.Kind);
                if (setting == route.MapSetting) continue;
                route.MapSetting = setting;
                route.SpawnRequested = setting?.Enabled == true && route.Live == null;
            }
        }
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var desired = order?.Event;
        if (desired != null && (desired.EndsAtUtc <= now || !CanDispatch(_routes[(int)desired.Convoy]))) desired = null;
        if (_mapEvent?.Id != desired?.Id) _scouts.SetEvent(desired);
        _mapEvent = desired;
        _appliedRevision = order?.Revision;
    }

    private void PublishMapStatus(int capacity, int reconnecting, int connecting)
    {
        if (_map == null || _clock < _nextMapStatus) return;
        _nextMapStatus = _clock + 1;
        var cells = new Dictionary<SurvivalMapPoint, int>();
        int connected = 0;
        foreach (var pilot in _pilots.Values)
        {
            if (!pilot.Connected) continue;
            connected++;
            if (!pilot.Body.CombatState.IsAlive) continue;
            Vector3 p = pilot.Body.CombatPosition;
            const float grid = SurvivalMapLayout.DensityGrid;
            var cell = new SurvivalMapPoint(Mathf.Round(p.X / grid) * grid, Mathf.Round(p.Z / grid) * grid);
            cells.TryGetValue(cell, out int count);
            cells[cell] = count + 1;
        }
        var density = new SurvivalMapDensity[cells.Count];
        int index = 0;
        foreach (var cell in cells) density[index++] = new(cell.Key, cell.Value);
        var convoys = new SurvivalMapConvoy[_routes.Length];
        for (int i = 0; i < convoys.Length; i++)
        {
            var route = _routes[i];
            SurvivalMapPoint? position = route.Live is { } live ? new(live.GlobalPosition.X, live.GlobalPosition.Z) : null;
            var tuning = position.HasValue ? route.Tuning : NextConvoyTuning(route);
            convoys[i] = new(route.Kind, CanDispatch(route), position, tuning.Speed, tuning.PatrolRadius,
                tuning.DisplayName(route.Kind), tuning.Description, tuning.PatrolCenter);
        }
        int naturalPickups = 0;
        foreach (Pickup pickup in _pickups)
            if (pickup.Natural) naturalPickups++;
        var energyStatus = new SurvivalEnergyStatus(_energyRevision, _lastRecallSequence, _pickups.Count,
            naturalPickups, _pickups.Count - naturalPickups, _energyPlan.PickupRadius);
        _map.Publish(new(DateTimeOffset.UtcNow, _appliedRevision, _mapEvent, convoys[0].Position, _scouts.MapFlocks(),
            density, connected, convoys, SurvivalMapLayout.CurrentVersion, _bots.Status(), _bots.Revision, energyStatus,
            new SurvivalRoomLoad(capacity, reconnecting, connecting),
            (int)MathF.Round(SurvivalProtocol.SectorRadius)));
    }

    private int DropValue(Pilot pilot) =>
        pilot.Energy * _tuning.DeathDropPercent / 100 + _rules.Get(pilot.Tier).Bounty;

    private void Scatter(Vector3 center, int energy, int maxClusters, float scatterRadius = 95f)
    {
        int count = Math.Min(maxClusters, energy);
        if (count == 0) return;
        Vector2 offset = new Vector2(center.X, center.Z) - SurvivalProtocol.PlayCenter;
        offset = offset.LimitLength(SurvivalProtocol.SectorRadius - 180f);
        center.X = SurvivalProtocol.PlayCenter.X + offset.X;
        center.Z = SurvivalProtocol.PlayCenter.Y + offset.Y;
        center.Y = Mathf.Max(SurvivalProtocol.SectorCenter.Y - 150f, center.Y);
        for (int n = 0; n < count; n++)
        {
            if (_pickups.Count >= MaxWorldPickups)
            {
                int index = _pickups.FindIndex(p => p.Natural && p.Attraction == null);
                if (index < 0) index = _pickups.FindIndex(p => p.Attraction == null);
                _pickups.RemoveAt(index < 0 ? 0 : index);
            }
            float angle = (n + (float)_random.NextDouble() * 0.5f) * Mathf.Tau / count;
            Vector3 scatter = new(Mathf.Cos(angle) * scatterRadius, 12f + 18f * (n % 3), Mathf.Sin(angle) * scatterRadius);
            AddPickup(center + scatter, energy / count + (n < energy % count ? 1 : 0), 54f, natural: false);
        }
    }

    private void AddPickup(Vector3 position, int energy, float lifetime, bool natural)
    {
        int id = unchecked(++_nextPickupId);
        byte variant = SurvivalEnergyCatalog.ResolveVariant(
            natural ? _energyPlan.NaturalModelId : _energyPlan.DropModelId, id);
        _pickups.Add(new(new(id, position, (ushort)energy, variant), _clock + lifetime, natural));
    }

    private static Vector3 SectorPoint(float angle, float radius, float altitude) =>
        new(SurvivalProtocol.SectorCenter.X + Mathf.Cos(angle) * radius, altitude,
            SurvivalProtocol.SectorCenter.Z + Mathf.Sin(angle) * radius);
}
