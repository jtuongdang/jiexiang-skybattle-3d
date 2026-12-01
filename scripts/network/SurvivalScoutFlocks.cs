using System;
using Godot;
using SkyBattle3D.Combat;
using SkyBattle3D.Flight;
using static SkyBattle3D.Network.SurvivalScoutProtocol;

namespace SkyBattle3D.Network;

/// <summary>Bounded server-side formations for the Scout Drone X1 farm objective.</summary>
internal sealed class SurvivalScoutFlocks : IDisposable
{
    private const float DefenseRadius = 1_050f;
    private const float InterestRadius = 2_400f;
    private const float PatrolRadius = 365f;
    private const float PatrolTurnRate = 0.18f;
    private const float AlertSeconds = 12f;
    private const float RespawnSeconds = 45f;

    private sealed class Flock(Vector3 center, float phase)
    {
        internal readonly Vector3 Home = center;
        internal Vector3 Center = center;
        internal Vector3 Destination = center;
        internal readonly SurvivalScoutDrone?[] Drones = new SurvivalScoutDrone?[DronesPerFlock];
        internal readonly float Phase = phase;
        internal double RespawnAt;
        internal double AlertUntil;
        internal int Attacker = -1;
        internal byte Alive;
    }

    private readonly CombatSimulation _combat;
    private readonly AircraftClassSpec _spec;
    private readonly Func<int, ServerPlayerAircraft?> _connectedPilot;
    private readonly Flock[] _flocks = new Flock[FlockCount];
    private readonly ScoutFlockMarker[] _markers = new ScoutFlockMarker[FlockCount];
    private readonly ScoutDronePose[] _poses = new ScoutDronePose[DroneCount];

    internal SurvivalScoutFlocks(CombatSimulation combat, int damage, Func<int, ServerPlayerAircraft?> connectedPilot)
    {
        _combat = combat;
        _spec = SurvivalScoutDrone.Spec with { GunDamage = damage };
        _connectedPilot = connectedPilot;
        for (int i = 0; i < _flocks.Length; i++)
        {
            float heading = (i + 0.45f) * Mathf.Tau / FlockCount;
            var home = SurvivalMapLayout.FlockHome(i);
            _flocks[i] = new(new(home.X, SurvivalProtocol.SectorCenter.Y + 85f + i * 35f, home.Z), heading);
        }
    }

    internal void SetEvent(SurvivalMapEvent? raid)
    {
        for (int i = 0; i < _flocks.Length; i++)
        {
            var flock = _flocks[i];
            flock.Destination = flock.Home;
            if (raid == null || i >= raid.ScoutFlocks) continue;
            var point = SurvivalMapLayout.EventFlock(raid.Focus, i);
            flock.Destination = new(point.X, flock.Home.Y, point.Z);
        }
    }

    internal SurvivalMapFlock[] MapFlocks()
    {
        var result = new SurvivalMapFlock[_flocks.Length];
        for (int i = 0; i < result.Length; i++)
        {
            var flock = _flocks[i];
            result[i] = new(i + 1, new(flock.Center.X, flock.Center.Z), flock.Alive);
        }
        return result;
    }

    internal void NoteAttack(DamageEvent damage, double now)
    {
        if (_spec.GunDamage == 0 || !OwnsActor(damage.VictimId) ||
            (damage.HullDamage <= 0f && damage.ShieldAbsorbed <= 0f))
            return;

        Flock flock = _flocks[(damage.VictimId - FirstActorId) / DronesPerFlock];
        if (FindTarget(flock, damage.AttackerId) == null) return;
        if (flock.Attacker != damage.AttackerId && now < flock.AlertUntil && FindTarget(flock, flock.Attacker) != null)
            return;
        flock.Attacker = damage.AttackerId;
        flock.AlertUntil = now + AlertSeconds;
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
                : flock.Center.MoveToward(flock.Destination, 78f * dt);
            byte aliveBefore = flock.Alive;
            flock.Alive = 0;
            float phase = (float)(now * PatrolTurnRate % Mathf.Tau) + flock.Phase;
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
            if (aliveBefore > 0) flock.RespawnAt = now + RespawnSeconds;
            if (hasPilots && now >= flock.RespawnAt)
                SpawnFlock(group, flock, phase);
        }
    }

    private ServerPlayerAircraft? FindTarget(Flock flock, int actorId) =>
        _connectedPilot(actorId) is { CombatState.IsAlive: true } pilot &&
        pilot.CombatPosition.DistanceSquaredTo(flock.Center) <= DefenseRadius * DefenseRadius ? pilot : null;

    private static Vector3 PatrolPosition(Flock flock, float angle, int lane) =>
        flock.Center + new Vector3(Mathf.Cos(angle) * PatrolRadius, (lane - 1) * 18f, Mathf.Sin(angle) * PatrolRadius);

    private void SpawnFlock(int group, Flock flock, float phase)
    {
        flock.Attacker = -1;
        flock.AlertUntil = 0;
        for (int lane = 0; lane < flock.Drones.Length; lane++)
        {
            int id = FirstActorId + group * DronesPerFlock + lane;
            float angle = phase - lane * 0.16f;
            Vector3 tangent = new(-Mathf.Sin(angle), 0f, Mathf.Cos(angle));
            var drone = new SurvivalScoutDrone { ActorId = id, Name = $"ScoutDrone{id}", Velocity = tangent * (PatrolRadius * PatrolTurnRate) };
            _combat.GetParent().AddChild(drone);
            drone.GlobalTransform = new(Basis.LookingAt(tangent), PatrolPosition(flock, angle, lane));
            drone.CombatState.SpecOverride = _spec;
            _combat.RegisterActor(drone);
            drone.CombatState.InvulnerableTimer = 0f;
            drone.CombatState.GunCooldownTimer = lane * 0.12f;
            flock.Drones[lane] = drone;
        }
        flock.Alive = DronesPerFlock;
    }

    private void StepDrone(Flock flock, SurvivalScoutDrone drone, ServerPlayerAircraft? target, float angle, int lane, float dt)
    {
        Vector3 position = drone.GlobalPosition;
        Vector3 tangent = new(-Mathf.Sin(angle), 0f, Mathf.Cos(angle));
        Vector3 velocity = tangent * (PatrolRadius * PatrolTurnRate) + (PatrolPosition(flock, angle, lane) - position) * 1.4f;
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

        drone.Velocity = drone.Velocity.MoveToward(velocity.LimitLength(155f), 130f * dt);
        Vector3 relative = position + drone.Velocity * dt - flock.Center;
        Vector3 contained = flock.Center + relative.LimitLength(DefenseRadius - 70f);
        drone.GlobalPosition = contained;
        drone.Velocity = (contained - position) / dt;
        if (aim.LengthSquared() < 0.01f) return;
        Vector3 forward = aim.Normalized();
        Vector3 up = Mathf.Abs(forward.Dot(Vector3.Up)) > 0.99f ? Vector3.Forward : Vector3.Up;
        Quaternion current = drone.GlobalBasis.GetRotationQuaternion().Normalized();
        Quaternion desired = Basis.LookingAt(forward, up).GetRotationQuaternion().Normalized();
        drone.GlobalBasis = new Basis(current.Slerp(desired, 1f - Mathf.Exp(-6f * dt)).Normalized());
        if (range is > 65f and < 590f && (-drone.GlobalBasis.Z).Dot(forward) > 0.9995f)
            _combat.TryFireGun(drone.ActorId);
    }

    internal byte[] Snapshot(uint tick, Vector3 observer)
    {
        int markerCount = 0, poseCount = 0;
        foreach (Flock flock in _flocks)
        {
            if (flock.Alive == 0) continue;
            _markers[markerCount++] = new(flock.Center, flock.Alive);
            foreach (var drone in flock.Drones)
            {
                if (drone == null || drone.GlobalPosition.DistanceSquaredTo(observer) > InterestRadius * InterestRadius)
                    continue;
                _poses[poseCount++] = new((byte)(drone.ActorId - FirstActorId), drone.GlobalPosition,
                    drone.GlobalBasis.GetRotationQuaternion(), drone.Velocity, (ushort)Mathf.Ceil(drone.CombatState.Health));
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
