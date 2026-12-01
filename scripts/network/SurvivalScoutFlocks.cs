using System;
using Godot;
using SkyBattle3D.Combat;
using SkyBattle3D.Flight;
using static SkyBattle3D.Network.SurvivalScoutProtocol;

namespace SkyBattle3D.Network;

/// <summary>Server-side drone formations for Survival farm objectives.</summary>
internal sealed class SurvivalScoutFlocks : IDisposable
{
    private const float InterestRadius = 2_400f;

    private sealed class Flock(Vector3 center, float phase, SurvivalDroneKind kind, SurvivalDroneTuning tuning)
    {
        internal readonly Vector3 Home = center;
        internal Vector3 Center = center;
        internal Vector3 Destination = center;
        internal readonly SurvivalScoutDrone?[] Drones = new SurvivalScoutDrone?[tuning.DronesPerFlock];
        internal readonly float Phase = phase;
        internal readonly SurvivalDroneKind Kind = kind;
        internal readonly SurvivalDroneTuning Tuning = tuning;
        internal readonly AircraftClassSpec Spec = SurvivalScoutDrone.CreateSpec(tuning);
        internal float TurnRate => Tuning.Speed * .43f / Tuning.PatrolRadius;
        internal float TransitSpeed => Mathf.Min(78f, Tuning.Speed * .5f);
        internal double RespawnAt;
        internal double AlertUntil;
        internal int Attacker = -1;
        internal byte Alive;
    }

    private readonly CombatSimulation _combat;
    private readonly Func<int, ServerPlayerAircraft?> _connectedPilot;
    private readonly Flock[] _flocks;
    private readonly ScoutFlockMarker[] _markers = new ScoutFlockMarker[SurvivalTuning.MaxFlocks];
    private readonly ScoutDronePose[] _poses = new ScoutDronePose[MaxVisibleDrones];

    internal SurvivalScoutFlocks(CombatSimulation combat, SurvivalTuning tuning, Func<int, ServerPlayerAircraft?> connectedPilot)
    {
        _combat = combat;
        _connectedPilot = connectedPilot;
        var flocks = new System.Collections.Generic.List<Flock>();
        foreach (var kind in Enum.GetValues<SurvivalDroneKind>())
        {
            var settings = tuning.Drone(kind);
            for (int local = 0; local < settings.Flocks; local++)
            {
                int index = flocks.Count;
                var home = SurvivalMapLayout.FlockHome(index);
                var center = new Vector3(home.X, SurvivalProtocol.SectorCenter.Y + 85f + (index % 4) * 35f, home.Z);
                flocks.Add(new(center, index * .7f, kind, settings));
            }
        }
        _flocks = flocks.ToArray();
    }

    internal int RewardForActor(int id)
    {
        int group = (id - FirstActorId) / MaxLanes;
        return OwnsActor(id) && group < _flocks.Length ? _flocks[group].Tuning.Reward : 0;
    }

    internal void SetEvent(SurvivalMapEvent? raid)
    {
        for (int i = 0; i < _flocks.Length; i++)
        {
            var flock = _flocks[i];
            flock.Destination = flock.Home;
            if (raid == null) continue;
            int rank = raid.FlockIds != null ? Array.IndexOf(raid.FlockIds, i + 1) : i;
            if (rank < 0 || rank >= raid.ScoutFlocks) continue;
            var point = SurvivalMapLayout.EventFlock(raid.Focus, rank);
            flock.Destination = new(point.X, flock.Home.Y, point.Z);
        }
    }

    internal SurvivalMapFlock[] MapFlocks()
    {
        var result = new SurvivalMapFlock[_flocks.Length];
        for (int i = 0; i < result.Length; i++)
        {
            var flock = _flocks[i];
            result[i] = new(i + 1, new(flock.Center.X, flock.Center.Z), flock.Alive, flock.Kind, flock.Drones.Length,
                new(flock.Home.X, flock.Home.Z), flock.TransitSpeed);
        }
        return result;
    }

    internal void NoteAttack(DamageEvent damage, double now)
    {
        if (!OwnsActor(damage.VictimId) ||
            (damage.HullDamage <= 0f && damage.ShieldAbsorbed <= 0f))
            return;

        int group = (damage.VictimId - FirstActorId) / MaxLanes;
        if (group >= _flocks.Length) return;
        Flock flock = _flocks[group];
        if (flock.Tuning.Damage == 0) return;
        if (FindTarget(flock, damage.AttackerId) == null) return;
        if (flock.Attacker != damage.AttackerId && now < flock.AlertUntil && FindTarget(flock, flock.Attacker) != null)
            return;
        flock.Attacker = damage.AttackerId;
        flock.AlertUntil = now + flock.Tuning.AlertSeconds;
    }

    internal void ForgetPilot(int actorId)
    {
        foreach (Flock flock in _flocks)
            if (flock.Attacker == actorId)
            {
                flock.Attacker = -1;
                flock.AlertUntil = 0;
            }
    }

    internal void Step(float dt, double now, bool hasPilots)
    {
        for (int group = 0; group < _flocks.Length; group++)
        {
            Flock flock = _flocks[group];
            flock.Center = flock.Alive == 0
                ? flock.Destination
                : flock.Center.MoveToward(flock.Destination, flock.TransitSpeed * dt);
            byte aliveBefore = flock.Alive;
            flock.Alive = 0;
            float phase = (float)(now * flock.TurnRate % Mathf.Tau) + flock.Phase;
            ServerPlayerAircraft? target = now < flock.AlertUntil ? FindTarget(flock, flock.Attacker) : null;
            // Force another hit to re-engage after the attacker leaves the area.
            if (target == null) flock.AlertUntil = 0;
            for (int lane = 0; lane < flock.Drones.Length; lane++)
            {
                if (flock.Drones[lane] is not { } drone) continue;
                if (!drone.CombatState.IsAlive)
                {
                    RemoveDrone(flock, lane);
                    continue;
                }
                flock.Alive++;
                StepDrone(flock, drone, target, phase - lane * 0.16f, lane, dt);
            }

            if (flock.Alive > 0) continue;
            if (aliveBefore > 0) flock.RespawnAt = now + flock.Tuning.RespawnSeconds;
            if (hasPilots && now >= flock.RespawnAt)
                SpawnFlock(group, flock, phase);
        }
    }

    private ServerPlayerAircraft? FindTarget(Flock flock, int actorId) =>
        _connectedPilot(actorId) is { CombatState.IsAlive: true } pilot &&
        pilot.CombatPosition.DistanceSquaredTo(flock.Center) <= flock.Tuning.DefenseRadius * flock.Tuning.DefenseRadius ? pilot : null;

    private static Vector3 PatrolPosition(Flock flock, float angle, int lane) =>
        flock.Center + new Vector3(Mathf.Cos(angle) * flock.Tuning.PatrolRadius, (lane - 1) * 18f, Mathf.Sin(angle) * flock.Tuning.PatrolRadius);

    private void SpawnFlock(int group, Flock flock, float phase)
    {
        flock.Attacker = -1;
        flock.AlertUntil = 0;
        for (int lane = 0; lane < flock.Drones.Length; lane++)
        {
            int id = FirstActorId + group * MaxLanes + lane;
            float angle = phase - lane * 0.16f;
            Vector3 tangent = new(-Mathf.Sin(angle), 0f, Mathf.Cos(angle));
            var drone = new SurvivalScoutDrone { ActorId = id, Kind = flock.Kind, Name = $"ScoutDrone{id}", Velocity = tangent * (flock.Tuning.PatrolRadius * flock.TurnRate) };
            _combat.GetParent().AddChild(drone);
            drone.GlobalTransform = new(Basis.LookingAt(tangent), PatrolPosition(flock, angle, lane));
            drone.CombatState.SpecOverride = flock.Spec;
            _combat.RegisterActor(drone);
            drone.CombatState.InvulnerableTimer = 0f;
            drone.CombatState.GunCooldownTimer = lane * 0.12f;
            flock.Drones[lane] = drone;
        }
        flock.Alive = (byte)flock.Drones.Length;
    }

    private void StepDrone(Flock flock, SurvivalScoutDrone drone, ServerPlayerAircraft? target, float angle, int lane, float dt)
    {
        Vector3 position = drone.GlobalPosition;
        Vector3 tangent = new(-Mathf.Sin(angle), 0f, Mathf.Cos(angle));
        Vector3 velocity = tangent * (flock.Tuning.PatrolRadius * flock.TurnRate) + (PatrolPosition(flock, angle, lane) - position) * 1.4f;
        Vector3 aim = velocity;
        float range = float.PositiveInfinity;
        if (target != null)
        {
            Vector3 offset = target.CombatPosition - position;
            range = offset.Length();
            Vector3 direction = offset.Normalized();
            Vector3 side = direction.Cross(Vector3.Up) * ((lane - 1) * 55f);
            velocity = target.CombatVelocity.LimitLength(85f) + side + direction * Mathf.Clamp((range - 265f) * 0.85f, -105f, 128f);
            aim = offset + target.CombatVelocity * (range / _combat.Config.GunMuzzleSpeed);
        }

        drone.Velocity = drone.Velocity.MoveToward(velocity.LimitLength(flock.Tuning.Speed), 130f * dt);
        Vector3 relative = position + drone.Velocity * dt - flock.Center;
        Vector3 contained = flock.Center + relative.LimitLength(flock.Tuning.DefenseRadius - 70f);
        contained.Y = Mathf.Max(contained.Y, SurvivalMapLayout.ScoutPatrolFloor);
        drone.GlobalPosition = contained;
        drone.Velocity = (contained - position) / dt;
        if (aim.LengthSquared() < 0.01f) return;
        Vector3 forward = aim.Normalized();
        Vector3 up = Mathf.Abs(forward.Dot(Vector3.Up)) > 0.99f ? Vector3.Forward : Vector3.Up;
        Quaternion current = drone.GlobalBasis.GetRotationQuaternion().Normalized();
        Quaternion desired = Basis.LookingAt(forward, up).GetRotationQuaternion().Normalized();
        drone.GlobalBasis = new Basis(current.Slerp(desired, 1f - Mathf.Exp(-6f * dt)).Normalized());
        if (range > 65f && range < flock.Tuning.AttackRange && (-drone.GlobalBasis.Z).Dot(forward) > 0.9995f)
            _combat.TryFireGun(drone.ActorId, maxRangeOverride: flock.Tuning.AttackRange);
    }

    internal byte[] Snapshot(uint tick, Vector3 observer)
    {
        int markerCount = 0, poseCount = 0;
        foreach (Flock flock in _flocks)
        {
            if (flock.Alive == 0) continue;
            _markers[markerCount++] = new(flock.Center, flock.Alive, flock.Kind, (ushort)flock.Tuning.Reward);
            foreach (var drone in flock.Drones)
            {
                if (drone is not { CombatState.IsAlive: true }) continue;
                if (drone.GlobalPosition.DistanceSquaredTo(observer) > InterestRadius * InterestRadius) continue;
                _poses[poseCount++] = new((byte)(drone.ActorId - FirstActorId), drone.Kind, drone.GlobalPosition,
                    drone.GlobalBasis.GetRotationQuaternion(), drone.Velocity, (ushort)Mathf.Ceil(drone.CombatState.Health),
                    (ushort)drone.CombatState.MaxHealth);
            }
        }
        return Write(tick, _markers.AsSpan(0, markerCount), _poses.AsSpan(0, poseCount));
    }

    private void RemoveDrone(Flock flock, int lane)
    {
        if (flock.Drones[lane] is not { } drone) return;
        _combat.RemoveProjectilesForActor(drone.ActorId);
        _combat.UnregisterActor(drone.ActorId);
        drone.QueueFree();
        flock.Drones[lane] = null;
    }

    public void Dispose()
    {
        foreach (Flock flock in _flocks)
            for (int lane = 0; lane < flock.Drones.Length; lane++)
                RemoveDrone(flock, lane);
    }
}
