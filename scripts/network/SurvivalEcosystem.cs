using System;
using System.Collections.Generic;
using Godot;
using SkyBattle3D.Combat;

namespace SkyBattle3D.Network;

/// <summary>Owns the resources and progression of one server-authoritative Survival world.</summary>
internal sealed class SurvivalEcosystem : IDisposable
{
    private const float PickupRadius = 55f;
    private const float PickupInterest = 2000f;
    private const int MaxWorldPickups = 192;
    private readonly SurvivalTuning _tuning;
    private readonly CombatSimulation _combat;
    private readonly SurvivalRules _rules;
    private readonly SurvivalScoutFlocks _scouts;
    private readonly Random _random;
    private readonly Dictionary<int, Pilot> _pilots = new();
    private readonly List<Pickup> _pickups = new(MaxWorldPickups);
    private readonly List<NearbyPickup> _nearby = new(MaxWorldPickups);
    private readonly List<SurvivalBountySnapshot> _bounties = new(SurvivalProtocol.MaxPilots);
    private readonly Collector[] _collectors = new Collector[SurvivalProtocol.MaxPilots];
    private SurvivalCargoCarrier? _ship;
    internal SurvivalCargoCarrier? LiveCarrier => _ship is { CombatState.IsAlive: true } ? _ship : null;
    private int _nextPickupId;
    private double _clock;
    private double _nextFarm;
    private double _nextShip;
    private float _shipAngle;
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
        internal int Energy;
        internal byte Tier = 1;
    }

    private readonly record struct Pickup(SurvivalPickupSnapshot Data, double ExpiresAt, bool Natural);
    private readonly record struct NearbyPickup(SurvivalPickupSnapshot Data, float DistanceSquared);

    private readonly struct Collector(Pilot pilot, Vector3 current)
    {
        internal Pilot Pilot { get; } = pilot;
        private readonly Vector3 _from = pilot.Previous;
        private readonly Vector3 _to = current;
        private readonly Vector3 _min = pilot.Previous.Min(current) - Vector3.One * PickupRadius;
        private readonly Vector3 _max = pilot.Previous.Max(current) + Vector3.One * PickupRadius;

        internal float ContactFraction(Vector3 point)
        {
            if (point.X < _min.X || point.Y < _min.Y || point.Z < _min.Z ||
                point.X > _max.X || point.Y > _max.Y || point.Z > _max.Z)
                return float.PositiveInfinity;

            return SurvivalRules.ContactFraction(_from, _to, point, PickupRadius);
        }
    }

    internal SurvivalEcosystem(CombatSimulation combat, SurvivalTuning tuning, Random? random = null)
    {
        _combat = combat;
        _tuning = tuning;
        _rules = SurvivalRules.P0(tuning);
        _scouts = new(combat, tuning.ScoutDroneDamage,
            actorId => _pilots.TryGetValue(actorId, out var pilot) && pilot.Connected ? pilot.Body : null);
        _nextShip = tuning.InitialSupplyDelaySeconds;
        _random = random ?? new Random();
    }

    internal void AddPilot(ServerPlayerAircraft body) => _pilots.Add(body.ActorId, new Pilot(body));
    internal void SetConnected(int actorId, bool connected)
    {
        if (_pilots.TryGetValue(actorId, out var pilot))
        {
            pilot.Connected = connected;
            pilot.CanCollect = false;
            if (!connected) _scouts.ForgetPilot(actorId);
        }
    }

    internal void RemovePilot(int actorId)
    {
        _scouts.ForgetPilot(actorId);
        if (!_pilots.Remove(actorId, out var pilot) || pilot.Energy == 0 || !pilot.Body.CombatState.IsAlive) return;
        Scatter(pilot.Body.CombatPosition, DropValue(pilot), 8);
    }

    internal Transform3D FindSpawn(ServerPlayerAircraft body)
    {
        Vector3 best = SurvivalProtocol.SectorCenter;
        float safest = -1f;
        for (int n = 0; n < 12; n++)
        {
            Vector3 candidate = SectorPoint((float)_random.NextDouble() * Mathf.Tau, 3300f,
                SurvivalProtocol.SectorCenter.Y + 80f + (body.SlotIndex % 3) * 65f);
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
        if (actorId == SurvivalProtocol.ShipActorId)
        {
            // CombatSimulation can be iterating its actor table while invoking this callback.
            Scatter(position, _tuning.SupplyEnergy, 12);
            _nextShip = _clock + _tuning.SupplyCooldownSeconds;
            return;
        }

        if (SurvivalScoutProtocol.OwnsActor(actorId))
        {
            Scatter(position, SurvivalScoutProtocol.EnergyPerDrone, 1, scatterRadius: 18f);
            return;
        }

        if (!_pilots.TryGetValue(actorId, out var pilot)) return;
        int reward = DropValue(pilot);
        pilot.Energy = 0;
        pilot.Tier = 1;
        pilot.CanCollect = false;
        pilot.Body.SetSurvivalLevel(1);
        Scatter(position, reward, 8);
    }

    internal void Step(float dt)
    {
        _clock += dt;
        RefreshMapEvent();
        MaintainResources(dt);
        PublishMapStatus();
        int collectorCount = 0;
        foreach (Pilot pilot in _pilots.Values)
        {
            var body = pilot.Body;
            Vector3 current = body.CombatPosition;
            if (body.CombatState.IsAlive && SurvivalProtocol.DistanceToBoundary(current) < 0)
                _combat.ApplyDamageToActor(-1, body, 10_000f, WeaponKind.Environment, current);

            bool ready = pilot.Connected && body.CombatState.IsAlive;
            if (ready && pilot.CanCollect && body.CombatState.InvulnerableTimer <= 0f)
                _collectors[collectorCount++] = new Collector(pilot, current);

            pilot.Previous = current;
            pilot.CanCollect = ready;
        }

        for (int i = _pickups.Count - 1; i >= 0; i--)
        {
            Pickup pickup = _pickups[i];
            if (_clock >= pickup.ExpiresAt)
            {
                _pickups.RemoveAt(i);
                continue;
            }

            Pilot? winner = null;
            float first = float.PositiveInfinity;
            for (int j = 0; j < collectorCount; j++)
            {
                ref readonly Collector collector = ref _collectors[j];
                float time = collector.ContactFraction(pickup.Data.Position);
                Pilot pilot = collector.Pilot;
                if (!float.IsFinite(time) || time > first ||
                    (time == first && winner != null && pilot.Body.ActorId > winner.Body.ActorId)) continue;
                winner = pilot;
                first = time;
            }
            if (winner == null) continue;
            winner.Energy = Math.Min(SurvivalRules.EnergyCap, winner.Energy + pickup.Data.Energy);
            _pickups.RemoveAt(i);
        }

        Array.Clear(_collectors, 0, collectorCount);
    }

    internal byte TierCount => _rules.TierCount;
    internal byte TierFor(int actorId) => _rules.TierAtEnergy(_pilots[actorId].Energy);
    internal byte AppliedTierFor(int actorId) => _pilots[actorId].Tier;
    internal void SetPilotTier(int actorId, byte tier) => _pilots[actorId].Tier = tier;
    internal void NoteScoutAttack(DamageEvent damage) => _scouts.NoteAttack(damage, _clock);
    internal byte[] ScoutSnapshot(uint tick, Vector3 observer) => _scouts.Snapshot(tick, observer);

    internal SurvivalWorldSnapshot Snapshot(uint tick, ServerPlayerAircraft observer, int connectedCount, byte dockedEscorts = 0)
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

        SurvivalShipSnapshot? ship = LiveCarrier is { } carrier
            ? new(carrier.CombatPosition, carrier.CombatVelocity, (ushort)Mathf.Ceil(carrier.CombatState.Health),
                (ushort)_tuning.SupplyHealth, (ushort)_tuning.SupplyEnergy, dockedEscorts)
            : null;
        return new(tick, self.Tier, _rules.TierCount, (ushort)self.Energy, _rules.NextThreshold(self.Tier),
            (byte)connectedCount, ship, nearby, _bounties.ToArray());
    }

    public void Dispose()
    {
        _map?.Dispose();
        _scouts.Dispose();
        _combat.UnregisterActor(SurvivalProtocol.ShipActorId);
    }

    private void MaintainResources(float dt)
    {
        int connected = 0;
        foreach (Pilot pilot in _pilots.Values)
            if (pilot.Connected) connected++;
        _scouts.Step(dt, _clock, connected > 0);

        if (_clock >= _nextFarm)
        {
            int natural = 0;
            foreach (Pickup pickup in _pickups)
                if (pickup.Natural) natural++;
            int target = _tuning.NaturalClusters + connected * _tuning.NaturalClustersPerPilot;
            int missing = Math.Min(target - natural, 12);
            for (int n = 0; n < missing && _pickups.Count < MaxWorldPickups - 32; n++)
            {
                float radius = n % 3 == 0 ? 3300f : Mathf.Sqrt((float)_random.NextDouble()) * 5000f;
                float angle = (float)_random.NextDouble() * Mathf.Tau;
                AddPickup(SectorPoint(angle, radius, SurvivalProtocol.SectorCenter.Y + 100f), _tuning.NaturalEnergy, 120f, natural: true);
            }
            _nextFarm = _clock + _tuning.NaturalIntervalSeconds;
        }

        if (_clock >= _nextShip && connected > 0 && LiveCarrier == null)
        {
            if (_ship == null)
            {
                _ship = new SurvivalCargoCarrier { Name = "SurvivalColossus" };
                _combat.GetParent().AddChild(_ship);
            }

            _shipAngle = (float)_random.NextDouble() * Mathf.Tau;
            MoveShip(_ship, 0);
            _combat.RegisterActor(_ship);
            var state = _ship.CombatState;
            state.AllowAutoRespawn = false;
            state.InvulnerableTimer = 0;
            state.MaxHealth = state.Health = _tuning.SupplyHealth;
            state.MaxShield = state.Shield = 0;
            _ship.CollisionLayer = 4;
        }
        if (LiveCarrier is { } carrier)
            MoveShip(carrier, dt);
    }

    private void MoveShip(SurvivalCargoCarrier carrier, float dt)
    {
        Vector3 center = SurvivalProtocol.SectorCenter + Vector3.Up * 65f;
        float radius = SurvivalMapLayout.CarrierOrbit;
        if (_mapEvent is { } raid)
        {
            center = new Vector3(raid.Focus.X, center.Y, raid.Focus.Z);
            radius = SurvivalMapLayout.EventOrbit;
        }
        float speed = _tuning.SupplySpeed;
        if (dt == 0)
        {
            carrier.GlobalPosition = center + new Vector3(Mathf.Cos(_shipAngle), 0, Mathf.Sin(_shipAngle)) * radius;
            carrier.Velocity = new Vector3(-Mathf.Sin(_shipAngle), 0, Mathf.Cos(_shipAngle)) * speed;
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
        if (carrier.Velocity.LengthSquared() > .01f)
            carrier.GlobalBasis = Basis.LookingAt(carrier.Velocity.Normalized());
    }

    private void RefreshMapEvent()
    {
        if (_map == null || _clock < _nextMapCheck) return;
        _nextMapCheck = _clock + .25;
        var order = _map.Order;
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var desired = order?.Event;
        if (desired?.EndsAtUtc <= now) desired = null;
        if (_mapEvent?.Id != desired?.Id) _scouts.SetEvent(desired);
        _mapEvent = desired;
        _appliedRevision = order?.Revision;
    }

    private void PublishMapStatus()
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
        SurvivalMapPoint? carrier = LiveCarrier is { } live ? new(live.GlobalPosition.X, live.GlobalPosition.Z) : null;
        _map.Publish(new(DateTimeOffset.UtcNow, _appliedRevision, _mapEvent, carrier, _scouts.MapFlocks(), density, connected));
    }

    private int DropValue(Pilot pilot) =>
        pilot.Energy * _tuning.DeathDropPercent / 100 + _rules.Get(pilot.Tier).Bounty;

    private void Scatter(Vector3 center, int energy, int maxClusters, float scatterRadius = 95f)
    {
        int count = Math.Min(maxClusters, energy);
        if (count == 0) return;
        Vector2 offset = new(center.X - SurvivalProtocol.SectorCenter.X, center.Z - SurvivalProtocol.SectorCenter.Z);
        offset = offset.LimitLength(SurvivalProtocol.SectorRadius - 180f);
        center.X = SurvivalProtocol.SectorCenter.X + offset.X;
        center.Z = SurvivalProtocol.SectorCenter.Z + offset.Y;
        center.Y = Mathf.Max(SurvivalProtocol.SectorCenter.Y - 150f, center.Y);
        for (int n = 0; n < count; n++)
        {
            if (_pickups.Count >= MaxWorldPickups)
            {
                int index = _pickups.FindIndex(p => p.Natural);
                _pickups.RemoveAt(index < 0 ? 0 : index);
            }
            float angle = (n + (float)_random.NextDouble() * 0.5f) * Mathf.Tau / count;
            Vector3 scatter = new(Mathf.Cos(angle) * scatterRadius, 12f + 18f * (n % 3), Mathf.Sin(angle) * scatterRadius);
            AddPickup(center + scatter, energy / count + (n < energy % count ? 1 : 0), 54f, natural: false);
        }
    }

    private void AddPickup(Vector3 position, int energy, float lifetime, bool natural) =>
        _pickups.Add(new(new(unchecked(++_nextPickupId), position, (ushort)energy), _clock + lifetime, natural));

    private static Vector3 SectorPoint(float angle, float radius, float altitude) =>
        new(SurvivalProtocol.SectorCenter.X + Mathf.Cos(angle) * radius, altitude,
            SurvivalProtocol.SectorCenter.Z + Mathf.Sin(angle) * radius);
}
