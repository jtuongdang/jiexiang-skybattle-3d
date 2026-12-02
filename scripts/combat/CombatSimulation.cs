using System;
using System.Collections.Generic;
using Godot;
using SkyBattle3D.Flight;
using SkyBattle3D.Network;
using SkyBattle3D.World;

namespace SkyBattle3D.Combat;

/// <summary>
/// Authoritative fixed-step combat simulation for guns, homing missiles, shields, health, and respawns.
/// Completely independent of UI, camera, audio, and visual nodes so offline and online server modes share it.
/// </summary>
public partial class CombatSimulation : Node
{
    public const uint FlightCollisionMask = 0b1111; // terrain, both aircraft layers, and foliage

    [Export] public CombatConfig Config { get; set; } = new();
    [Export] public bool WeaponsEnabled { get; set; } = true;
    [Export] public bool AuthoritativeSimulation { get; set; } = true;
    [Export] public bool HasOcean { get; set; } = true;
    internal bool TrainingLaserEnabled { get; set; }

    public event Action<int, Vector3, Vector3>? GunShotFired;
    public event Action<int, LaserFirePhase, float, float>? LaserPhaseChanged;
    public event Action<int, Vector3>? MissileLaunched;
    public event Action<DamageEvent>? DamageApplied;
    public event Action<int, Vector3>? ActorExploded;
    public event Action<int>? ActorRespawned;
    public event Action<Vector3, bool>? MissileDetonated;
    internal event Action<Vector3, Vector3, Vector3>? CoastScraped;
    public event Action? ArenaCleared;

    private readonly Dictionary<int, ICombatActor> _actors = new();
    private readonly List<BulletInstance> _bullets = new(256);
    private readonly List<MissileInstance> _missiles = new(32);
    private readonly SpatialBuckets<ICombatActor> _actorGrid = new(640f);
    private readonly List<int> _actorCandidates = new();
    private float _maxHitExtent;
    private int _nextProjectileId = 1;
    private bool _gunBarrelToggle;
    private PhysicsRayQueryParameters3D? _terrainRayQuery;

    public IReadOnlyDictionary<int, ICombatActor> Actors => _actors;
    public IReadOnlyList<BulletInstance> ActiveBullets => _bullets;
    public IReadOnlyList<MissileInstance> ActiveMissiles => _missiles;

    public void RegisterActor(ICombatActor actor, bool clearStats = true)
    {
        _actors[actor.ActorId] = actor;
        actor.CombatState.ResetFull(Config, clearStats);
    }

    public void UnregisterActor(int actorId)
    {
        _actors.Remove(actorId);
    }

    public ICombatActor? GetActor(int actorId)
    {
        return _actors.TryGetValue(actorId, out ICombatActor? a) ? a : null;
    }

    public void ResetArena(bool clearActorStats = true)
    {
        ClearProjectiles();
        foreach (ICombatActor actor in _actors.Values)
        {
            bool wasAlive = actor.CombatState.IsAlive;
            actor.CombatState.ResetFull(Config, clearActorStats);
            if (!wasAlive && AuthoritativeSimulation)
            {
                actor.OnCombatRespawned();
            }
        }

        ArenaCleared?.Invoke();
    }

    public void ClearProjectiles()
    {
        _bullets.Clear();
        _missiles.Clear();
    }

    internal void RemoveProjectilesForActor(int actorId)
    {
        _bullets.RemoveAll(projectile => projectile.OwnerId == actorId);
        _missiles.RemoveAll(projectile => projectile.OwnerId == actorId || projectile.TargetActorId == actorId);
    }

    public override void _PhysicsProcess(double delta)
    {
        float dt = (float)delta;
        if (dt <= 0.0f)
        {
            return;
        }

        if (!AuthoritativeSimulation)
        {
            // In Online Client mode, only advance cosmetic visual tracer positions locally; Server owns hits/locks/missiles
            StepCosmeticClientBulletsOnly(dt);
            return;
        }

        _actorGrid.Reset();
        _maxHitExtent = 0f;
        foreach (var actor in _actors.Values)
        {
            _actorGrid.Add(actor, actor.CombatPosition);
            float extent = actor.CombatState.AircraftClass != AircraftClassId.Colossus ? actor.CombatHitRadius
                : actor is SurvivalCargoCarrier { Kind: not SurvivalConvoyKind.Colossus } ship
                    ? SurvivalCargoCarrier.HullSize(ship.Kind).Length() * .5f : 356f;
            _maxHitExtent = Mathf.Max(_maxHitExtent, extent);
        }
        StepActorStatesAndLocks(dt);
        StepBullets(dt);
        StepMissiles(dt);
    }

    public override void _ExitTree()
    {
        _terrainRayQuery?.Dispose();
        _terrainRayQuery = null;
    }

    public void EmitRemoteGunShot(int shooterId, int teamId, Vector3 muzzlePos, Vector3 bulletVel)
    {
        _bullets.Add(new BulletInstance
        {
            Id = _nextProjectileId++,
            OwnerId = shooterId,
            TeamId = teamId,
            Position = muzzlePos,
            PreviousPosition = muzzlePos,
            Velocity = bulletVel,
            MaxRange = Config.GunMaxRange,
            Damage = 0.0f
        });
        GunShotFired?.Invoke(shooterId, muzzlePos, bulletVel);
    }

    public void EmitRemoteDamage(in DamageEvent ev) => DamageApplied?.Invoke(ev);
    public void EmitRemoteExplosion(int actorId, Vector3 pos) => ActorExploded?.Invoke(actorId, pos);
    public void EmitRemoteMissileDetonated(Vector3 pos, bool hitActor) => MissileDetonated?.Invoke(pos, hitActor);
    internal void EmitMissileLaunched(int ownerId, Vector3 position) => MissileLaunched?.Invoke(ownerId, position);

    internal void ClearRemoteArena()
    {
        ClearProjectiles();
        ArenaCleared?.Invoke();
    }

    public void SyncRemoteMissiles(IReadOnlyList<MissileNetState> netMissiles)
    {
        _missiles.Clear();
        foreach (var nm in netMissiles)
        {
            _missiles.Add(new MissileInstance
            {
                Id = nm.Id,
                VisualAircraftClass = nm.VisualAircraftClass,
                VisualLaunchUp = nm.VisualLaunchUp,
                Age = nm.VisualAge,
                OwnerId = 0,
                TeamId = 0,
                TargetActorId = -1,
                Position = nm.Position,
                PreviousPosition = nm.Position,
                Direction = nm.Direction,
                Speed = Config.MissileSpeed,
                Active = true
            });
        }
    }

    private void StepCosmeticClientBulletsOnly(float dt)
    {
        for (int i = _bullets.Count - 1; i >= 0; i--)
        {
            BulletInstance b = _bullets[i];
            Vector3 step = b.Velocity * dt;
            b.PreviousPosition = b.Position;
            b.Position += step;
            b.DistanceTraveled += step.Length();
            if ((HasOcean && b.Position.Y <= 0.2f) || b.DistanceTraveled >= b.MaxRange)
            {
                _bullets.RemoveAt(i);
            }
        }
    }

    public const float StealthDetectionRangeMeters = 160.0f;

    public bool TryActivateShieldOvercharge(int actorId) => TryActivateAbility(actorId);

    public bool TryActivateAbility(int actorId)
    {
        if (!_actors.TryGetValue(actorId, out ICombatActor? actor))
        {
            return false;
        }

        CombatantState st = actor.CombatState;
        if (!st.IsAlive || st.Titanclaw != null || st.AbilityCooldownTimer > 0.0f)
        {
            return false;
        }

        st.AbilityCooldownTimer = st.AbilityCooldownSeconds;
        st.AbilityActiveTimer = st.AbilityDurationSeconds;
        st.AbilityActivations++;

        switch (st.AbilityKind)
        {
            case AircraftAbilityKind.EnergyShield:
                st.Shield = Mathf.Min(st.MaxShield, st.Shield + Config.ShieldAbilityInstantRestore);
                break;

            case AircraftAbilityKind.HyperDash:
                st.PendingHyperDashBoostGrant = true;
                BreakEnemyLocksAndMissilesAgainst(actor, minBreakDist: 110.0f);
                break;

            case AircraftAbilityKind.HeavyBarrage:
                st.BarrageSalvosRemaining = 6;
                st.BarrageIntervalTimer = 0.0f;
                FireHeavyBarrageSalvo(actor);
                st.BarrageSalvosRemaining--;
                st.BarrageIntervalTimer = 0.18f;
                break;

            case AircraftAbilityKind.RadarStealth:
                BreakEnemyLocksAndMissilesAgainst(actor, minBreakDist: StealthDetectionRangeMeters);
                break;
        }

        return true;
    }

    public bool TryActivateTitanclaw(int actorId, FlightState flight, TitanclawAbility ability)
    {
        if (!AuthoritativeSimulation || !WeaponsEnabled ||
            !_actors.TryGetValue(actorId, out ICombatActor? actor) || !actor.CombatState.IsAlive ||
            actor.CombatState.Titanclaw is not { } reactor || !reactor.Activate(ability, flight,
                actor.CombatState.AbilityDurationSeconds, actor.CombatState.AbilityCooldownSeconds))
        {
            return false;
        }

        actor.CombatState.AbilityActivations++;
        return true;
    }

    private void ApplyMagmaField(ICombatActor source, TitanclawAbility ability)
    {
        if (!WeaponsEnabled || IsPositionWeaponsSuppressed(source, source.CombatPosition)) return;

        TitanclawAbilitySpec spec = TitanclawDefinition.Ability(ability);
        var space = GetViewport().FindWorld3D().DirectSpaceState;
        foreach (ICombatActor target in _actors.Values)
        {
            if (target.TeamId == source.TeamId || !target.CombatState.IsAlive ||
                IsPositionWeaponsSuppressed(source, target.CombatPosition)) continue;

            float distance = target.CombatPosition.DistanceTo(source.CombatPosition);
            if (distance > spec.Range) continue;
            var obstruction = PhysicsRayQueryParameters3D.Create(source.CombatPosition, target.CombatPosition, 9u);
            if (space.IntersectRay(obstruction).Count != 0) continue;

            float damage = spec.Damage * Mathf.Lerp(1f, 0.35f, distance / spec.Range);
            ApplyDamageToActor(source.ActorId, target, damage, WeaponKind.MagmaReactor, target.CombatPosition);
        }
    }

    private static bool IsPositionWeaponsSuppressed(ICombatActor source, Vector3 position) =>
        source is SkyBattle3D.Network.ServerPlayerAircraft server &&
        server.IsPositionWeaponsSuppressed?.Invoke(position) == true;

    private void BreakEnemyLocksAndMissilesAgainst(ICombatActor protectedActor, float minBreakDist)
    {
        foreach (ICombatActor other in _actors.Values)
        {
            if (other.CombatState.CandidateTargetId == protectedActor.ActorId &&
                other.CombatPosition.DistanceTo(protectedActor.CombatPosition) > minBreakDist)
            {
                other.CombatState.CandidateTargetId = -1;
                other.CombatState.LockProgress01 = 0.0f;
            }
        }

        foreach (MissileInstance m in _missiles)
        {
            if (m.Active && m.TargetActorId == protectedActor.ActorId &&
                m.Position.DistanceTo(protectedActor.CombatPosition) > minBreakDist)
            {
                m.TargetActorId = -1;
            }
        }
    }

    private void FireHeavyBarrageSalvo(ICombatActor shooter)
    {
        if (!WeaponsEnabled || !shooter.CombatState.IsAlive)
        {
            return;
        }

        Basis b = shooter.CombatBasis.Orthonormalized();
        Vector3 forward = (-b.Z).Normalized();
        Vector3 right = b.X.Normalized();
        Vector3 up = b.Y.Normalized();

        for (int side = -1; side <= 1; side += 2)
        {
            shooter.CombatState.ShotsFired++;
            Vector3 podMuzzle = shooter.CombatPosition + forward * 4.1f + right * (side * 2.25f) - up * 0.22f;
            Vector3 shellVel = forward * 820.0f;

            _bullets.Add(new BulletInstance
            {
                Id = _nextProjectileId++,
                OwnerId = shooter.ActorId,
                TeamId = shooter.TeamId,
                Position = podMuzzle,
                PreviousPosition = podMuzzle,
                Velocity = shellVel,
                MaxRange = Config.GunMaxRange * 1.1f,
                Damage = 92.0f,
                HitRadiusOverride = 7.4f
            });
            GunShotFired?.Invoke(shooter.ActorId, podMuzzle, shellVel);
        }
    }

    public bool TryFireGun(int actorId, float aimDispersionDeg = 0.0f, float? maxRangeOverride = null)
    {
        if (!WeaponsEnabled || !_actors.TryGetValue(actorId, out ICombatActor? shooter) || CanUseLaser(shooter))
        {
            return false;
        }

        CombatantState st = shooter.CombatState;
        if (!st.IsAlive || st.GunCooldownTimer > 0.0f)
        {
            return false;
        }

        st.GunCooldownTimer = st.GunFireInterval;
        st.ShotsFired++;

        Basis b = shooter.CombatBasis.Orthonormalized();
        Vector3 forward = (-b.Z).Normalized();
        Vector3 right = b.X.Normalized();
        Vector3 up = b.Y.Normalized();

        if (aimDispersionDeg > 0.01f)
        {
            float rx = (GD.Randf() * 2.0f - 1.0f) * Mathf.DegToRad(aimDispersionDeg);
            float ry = (GD.Randf() * 2.0f - 1.0f) * Mathf.DegToRad(aimDispersionDeg);
            forward = (forward + right * rx + up * ry).Normalized();
        }

        _gunBarrelToggle = !_gunBarrelToggle;
        float sideSign = _gunBarrelToggle ? 1.0f : -1.0f;
        float muzzleDepth = st.Titanclaw != null ? -st.SpecOverride?.TrainingLaser?.MuzzleOffset.Z ?? 11.8f : 4.4f;
        Vector3 muzzlePos = shooter.CombatPosition + forward * muzzleDepth + right * (sideSign * 1.15f) - up * 0.15f;
        Vector3 bulletVel = forward * Config.GunMuzzleSpeed;

        BulletInstance bullet = new()
        {
            Id = _nextProjectileId++,
            OwnerId = shooter.ActorId,
            TeamId = shooter.TeamId,
            Position = muzzlePos,
            PreviousPosition = muzzlePos,
            Velocity = bulletVel,
            MaxRange = maxRangeOverride ?? Config.GunMaxRange,
            Damage = st.GunDamage * (st.Titanclaw?.Timers.Crown > 0f ? TitanclawDefinition.CrownGunMultiplier : 1f)
        };

        _bullets.Add(bullet);
        GunShotFired?.Invoke(shooter.ActorId, muzzlePos, bulletVel);
        return true;
    }

    public bool CanUseTrainingLaser(ICombatActor actor) =>
        AuthoritativeSimulation && actor is PlayerAircraft { OnlineNetworkControlled: false, TrainingLaser: { } laser }
        && (TrainingLaserEnabled || laser.Heavy != null);

    private bool CanUseLaser(ICombatActor actor) => AuthoritativeSimulation
        && (CanUseTrainingLaser(actor) || actor is ServerPlayerAircraft { OnlineLaserSpec: not null });

    internal void BeginLaser(ICombatActor shooter) => shooter.CombatState.ShotsFired++;

    internal void EmitLaserPhase(int actorId, LaserFirePhase phase, float elapsed, float chargeSeconds) =>
        LaserPhaseChanged?.Invoke(actorId, phase, elapsed, chargeSeconds);

    internal bool ApplyLaserDamage(ICombatActor shooter, ICombatActor target, float damage,
        Vector3 point, bool countHit)
    {
        if (!WeaponsEnabled || !CanUseLaser(shooter) || !shooter.CombatState.IsAlive || !target.CombatState.IsAlive
            || target.TeamId == shooter.TeamId || !ReferenceEquals(GetActor(target.ActorId), target)
            || IsPositionWeaponsSuppressed(shooter, target.CombatPosition))
            return false;

        DamageEvent result = ApplyDamageToActor(shooter.ActorId, target, damage, WeaponKind.Laser, point, countHit);
        return result.ShieldAbsorbed > 0.0f || result.HullDamage > 0.0f;
    }

    internal ICombatActor? FindHeavyLaserTarget(ICombatActor shooter, RayCast3D ray, float range)
    {
        ICombatActor? best = null;
        float bestAlignment = Mathf.Cos(Mathf.DegToRad(Config.MissileLockConeDegrees));
        Vector3 forward = -shooter.CombatBasis.Z.Normalized();
        foreach (ICombatActor target in _actors.Values)
        {
            if (target.TeamId == shooter.TeamId || !target.CombatState.IsAlive ||
                IsPositionWeaponsSuppressed(shooter, target.CombatPosition)) continue;
            Vector3 offset = target.CombatPosition - shooter.CombatPosition;
            float distance = offset.Length();
            if (distance < 8 || distance > range ||
                (target.CombatState.IsStealthCloaked && distance > StealthDetectionRangeMeters)) continue;
            float alignment = forward.Dot(offset / distance);
            if (alignment < bestAlignment) continue;
            ray.TargetPosition = ray.ToLocal(target.CombatPosition);
            ray.ForceRaycastUpdate();
            // A clear ray may end inside an open ship mesh. Terrain and other bodies still block the shot.
            if (ray.IsColliding() && !ReferenceEquals(ray.GetCollider(), target)) continue;
            if (HasOcean && target.CombatPosition.Y < .2f) continue;
            bestAlignment = alignment;
            best = target;
        }
        return best;
    }

    public bool TryFireMissile(int actorId, float? damageOverride = null)
    {
        if (!WeaponsEnabled || !_actors.TryGetValue(actorId, out ICombatActor? shooter))
        {
            return false;
        }

        CombatantState st = shooter.CombatState;
        if (!st.IsAlive || st.MissileCharges <= 0 || !st.HasFullLock)
        {
            return false;
        }

        if (!_actors.TryGetValue(st.CandidateTargetId, out ICombatActor? target) || !target.CombatState.IsAlive)
        {
            return false;
        }

        st.MissileCharges--;
        st.MissilesFired++;
        if (st.MissileRechargeTimer <= 0.0f)
        {
            st.MissileRechargeTimer = Config.MissileRechargeSeconds;
        }

        Basis b = shooter.CombatBasis.Orthonormalized();
        Vector3 forward = (-b.Z).Normalized();
        float launchDepth = st.AircraftClass == AircraftClassId.Colossus ? 350f
            : st.Titanclaw != null ? -st.SpecOverride?.TrainingLaser?.MuzzleOffset.Z ?? 11.8f : 3.8f;
        Vector3 launchPos = shooter.CombatPosition + forward * launchDepth - b.Y.Normalized() * 0.65f;

        MissileInstance missile = new()
        {
            Id = _nextProjectileId++,
            VisualAircraftClass = (int)st.AircraftClass,
            VisualLaunchUp = b.Y,
            OwnerId = shooter.ActorId,
            TeamId = shooter.TeamId,
            TargetActorId = target.ActorId,
            Position = launchPos,
            PreviousPosition = launchPos,
            Direction = forward,
            Speed = Mathf.Max(Config.MissileSpeed, shooter.CombatVelocity.Length() + 140.0f),
            TurnRateRad = Mathf.DegToRad(Config.MissileTurnRateDegrees),
            Damage = damageOverride ?? (st.AircraftClass == AircraftClassId.Colossus ? 2200 : Config.MissileDamage),
            ProximityRadius = Config.MissileProximityRadius,
            MaxLifetime = st.AircraftClass == AircraftClassId.Colossus ? 30 : Config.MissileMaxLifetime
        };

        _missiles.Add(missile);
        EmitMissileLaunched(missile.OwnerId, missile.Position);
        return true;
    }

    public bool ResolveFlightCollision(CharacterBody3D aircraft, bool hitWater)
    {
        if (aircraft is ICombatActor carrier && carrier.CombatState.AircraftClass == AircraftClassId.Colossus) return false;
        if (!AuthoritativeSimulation || aircraft is not ICombatActor actor || !actor.CombatState.IsAlive)
        {
            return false;
        }

        for (int i = 0; i < aircraft.GetSlideCollisionCount(); i++)
        {
            KinematicCollision3D collision = aircraft.GetSlideCollision(i);
            if (collision.GetCollider() is ICombatActor other)
            {
                if (!other.CombatState.IsAlive || other.ActorId == actor.ActorId)
                {
                    continue;
                }
                if (other.CombatState.AircraftClass != AircraftClassId.Colossus) DestroyInCrash(other, collision.GetPosition());
            }

            DestroyInCrash(actor, collision.GetPosition());
            return true;
        }

        if (HasOcean && hitWater)
        {
            DestroyInCrash(actor, actor.CombatPosition);
            return true;
        }

        return false;
    }

    internal bool ResolveCoastContact(PlayerAircraft aircraft, Vector3 incoming, Vector3 angularVelocity)
    {
        if (!AuthoritativeSimulation || !aircraft.CombatState.IsAlive) return false;

        float strongest = 0f;
        bool hull = false;
        Vector3 point = Vector3.Zero;
        Vector3 normal = Vector3.Zero;
        string part = string.Empty;
        for (int i = 0; i < aircraft.GetSlideCollisionCount(); i++)
        {
            KinematicCollision3D slide = aircraft.GetSlideCollision(i);
            for (int contact = 0; contact < slide.GetCollisionCount(); contact++)
            {
                if (slide.GetCollider(contact) is not StaticBody3D terrain || (terrain.CollisionLayer & 1u) == 0)
                    return ResolveFlightCollision(aircraft, hitWater: false);

                Vector3 position = slide.GetPosition(contact);
                Vector3 surfaceNormal = slide.GetNormal(contact);
                Vector3 relativeMotion = incoming + angularVelocity.Cross(position - aircraft.GlobalPosition)
                    - slide.GetColliderVelocity(contact);
                float closingSpeed = -surfaceNormal.Dot(relativeMotion);
                if (closingSpeed < 2f) continue;

                var shape = slide.GetLocalShape(contact) as CollisionShape3D;
                bool coreHit = shape == null || shape.Name == "CoastFuselage";
                float severity = closingSpeed / (coreHit ? 55f : 66f);
                if (severity <= strongest) continue;

                strongest = severity;
                hull = coreHit;
                point = position;
                normal = surfaceNormal;
                part = coreHit ? "THÂN"
                    : shape!.Name == "CoastPortWing" || shape.Name == "CoastStarboardWing" ? "CÁNH" : "ĐUÔI";
            }
        }

        if (strongest >= 1f)
        {
            DestroyInCrash(aircraft, point);
            return true;
        }
        if (strongest <= 0f || !aircraft.CanApplyCoastScrape) return false;

        CombatantState state = aircraft.CombatState;
        float damage = Mathf.Min(state.Health, state.MaxHealth * (0.012f + 0.58f * strongest * strongest) * (hull ? 1f : 0.65f));
        if (damage >= state.Health - 0.01f)
        {
            DestroyInCrash(aircraft, point);
            return true;
        }
        state.Health -= damage;
        state.TimeSinceLastHit = 0f;
        aircraft.RegisterCoastScrape(part, damage);
        DamageApplied?.Invoke(new DamageEvent(-1, aircraft.ActorId, WeaponKind.Environment, 0f, damage, false, false, point));
        CoastScraped?.Invoke(point, normal, incoming.Slide(normal));
        return false;
    }

    private void DestroyInCrash(ICombatActor actor, Vector3 impact)
    {
        CombatantState state = actor.CombatState;
        if (!state.IsAlive)
        {
            return;
        }

        float hullDamage = state.Health;
        state.Health = 0.0f;
        state.Shield = 0.0f;
        DestroyActor(actor, attacker: null);
        DamageApplied?.Invoke(new DamageEvent(-1, actor.ActorId, WeaponKind.Environment, 0.0f, hullDamage, false, true, impact));
    }

    private void StepActorStatesAndLocks(float dt)
    {
        // Reset incoming missile counters before recounting active missiles
        foreach (ICombatActor actor in _actors.Values)
        {
            actor.CombatState.IncomingMissileCount = 0;
        }

        foreach (MissileInstance m in _missiles)
        {
            if (m.Active && _actors.TryGetValue(m.TargetActorId, out ICombatActor? tgt) && tgt.CombatState.IsAlive)
            {
                tgt.CombatState.IncomingMissileCount++;
            }
        }

        float cosLockCone = Mathf.Cos(Mathf.DegToRad(Config.MissileLockConeDegrees));

        for (int actorIndex = 0; actorIndex < _actorGrid.Count; actorIndex++)
        {
            ICombatActor actor = _actorGrid[actorIndex];
            CombatantState st = actor.CombatState;

            if (!st.IsAlive)
            {
                if (!st.AllowAutoRespawn)
                {
                    continue;
                }
                st.RespawnTimer -= dt;
                if (st.RespawnTimer <= 0.0f)
                {
                    st.ResetFull(Config, clearStats: false);
                    actor.OnCombatRespawned();
                    ActorRespawned?.Invoke(actor.ActorId);
                    _actorGrid.Move(actorIndex, actor.CombatPosition);
                }
                continue;
            }

            if (st.InvulnerableTimer > 0.0f)
            {
                st.InvulnerableTimer = Mathf.Max(0.0f, st.InvulnerableTimer - dt);
            }

            if (st.GunCooldownTimer > 0.0f)
            {
                st.GunCooldownTimer = Mathf.Max(0.0f, st.GunCooldownTimer - dt);
            }

            if (st.AbilityActiveTimer > 0.0f)
            {
                st.AbilityActiveTimer = Mathf.Max(0.0f, st.AbilityActiveTimer - dt);
            }

            if (st.AbilityCooldownTimer > 0.0f)
            {
                st.AbilityCooldownTimer = Mathf.Max(0.0f, st.AbilityCooldownTimer - dt);
            }

            if (st.Titanclaw is { } reactor)
            {
                var (dominionPulse, singularityRelease) = reactor.Step(dt);
                if (dominionPulse) ApplyMagmaField(actor, TitanclawAbility.Dominion);
                if (singularityRelease) ApplyMagmaField(actor, TitanclawAbility.Singularity);
            }

            if (st.BarrageSalvosRemaining > 0)
            {
                st.BarrageIntervalTimer -= dt;
                if (st.BarrageIntervalTimer <= 0.0f)
                {
                    FireHeavyBarrageSalvo(actor);
                    st.BarrageSalvosRemaining--;
                    st.BarrageIntervalTimer = 0.18f;
                }
            }

            // Missile ammo regeneration
            if (st.MissileCharges < st.MaxMissileCharges)
            {
                st.MissileRechargeTimer -= dt;
                if (st.MissileRechargeTimer <= 0.0f)
                {
                    st.MissileCharges++;
                    st.MissileRechargeTimer = st.MissileCharges < st.MaxMissileCharges
                        ? Config.MissileRechargeSeconds
                        : 0.0f;
                }
            }

            // Shield passive regeneration after delay
            st.TimeSinceLastHit += dt;
            if (st.TimeSinceLastHit >= Config.ShieldRegenDelaySeconds && st.Shield < st.MaxShield)
            {
                st.Shield = Mathf.Min(st.MaxShield, st.Shield + Config.ShieldRegenPerSecond * dt);
            }

            if (actor is SurvivalScoutDrone or SurvivalCargoCarrier) continue;
            if (actor is BotAircraft { SurvivalPilot: not null, RestrictedLockTargetId: -1 }) continue;

            // Target Lock-on evaluation: pick best enemy inside forward lock cone & range (respects Phantom V Radar Stealth!)
            Vector3 forward = (-actor.CombatBasis.Z).Normalized();
            int bestTargetId = -1;
            float bestDot = cosLockCone;
            int? restrictedTargetId = (actor as BotAircraft)?.RestrictedLockTargetId;
            Vector3 position = actor.CombatPosition;
            bool carrier = st.AircraftClass == AircraftClassId.Colossus;
            Vector3 search = Vector3.One * (carrier ? 5500f : Mathf.Max(StealthDetectionRangeMeters, Config.MissileLockRange));
            _actorGrid.Collect(position - search, position + search, _actorCandidates);
            foreach (int candidate in _actorCandidates)
            {
                ICombatActor other = _actorGrid[candidate];
                if ((restrictedTargetId is int targetId && other.ActorId != targetId) ||
                    other.ActorId == actor.ActorId || other.TeamId == actor.TeamId || !other.CombatState.IsAlive)
                {
                    continue;
                }

                if (carrier && other.CombatState.AircraftClass != AircraftClassId.Colossus)
                    continue;
                Vector3 toEnemy = other.CombatPosition - position;
                float distSquared = toEnemy.LengthSquared();
                float maxDetectRange = carrier ? 5500 :
                    other.CombatState.IsStealthCloaked
                    ? StealthDetectionRangeMeters
                    : Config.MissileLockRange;
                if (distSquared < 64f || maxDetectRange < 0f || distSquared > maxDetectRange * maxDetectRange)
                {
                    continue;
                }

                float dot = forward.Dot(toEnemy / Mathf.Sqrt(distSquared));
                if (dot >= bestDot)
                {
                    bestDot = dot;
                    bestTargetId = other.ActorId;
                }
            }

            if (bestTargetId >= 0)
            {
                if (st.CandidateTargetId != bestTargetId)
                {
                    st.CandidateTargetId = bestTargetId;
                    st.LockProgress01 = 0.0f;
                }
                else
                {
                    float rate = 1.0f / Mathf.Max(0.15f, st.MissileLockAcquireSeconds);
                    st.LockProgress01 = Mathf.Min(1.0f, st.LockProgress01 + rate * dt);
                }
            }
            else
            {
                if (st.LockProgress01 > 0.0f)
                {
                    st.LockProgress01 = Mathf.Max(0.0f, st.LockProgress01 - Config.MissileLockDecayRate * dt);
                    if (st.LockProgress01 <= 0.001f)
                    {
                        st.CandidateTargetId = -1;
                    }
                }
                else
                {
                    st.CandidateTargetId = -1;
                }
            }
        }
    }

    private void StepBullets(float dt)
    {
        PhysicsDirectSpaceState3D? space = GetViewport()?.World3D?.DirectSpaceState;

        for (int i = _bullets.Count - 1; i >= 0; i--)
        {
            BulletInstance b = _bullets[i];
            if (!b.Active)
            {
                _bullets.RemoveAt(i);
                continue;
            }

            b.PreviousPosition = b.Position;
            Vector3 step = b.Velocity * dt;
            b.Position += step;
            b.DistanceTraveled += step.Length();

            // Sea / terrain ray check
            if ((HasOcean && b.Position.Y <= 0.2f) || RayHitsTerrain(space, b.PreviousPosition, b.Position))
            {
                _bullets.RemoveAt(i);
                continue;
            }

            bool hitEnemy = false;
            float bulletRadius = b.HitRadiusOverride > 0.01f ? b.HitRadiusOverride : Config.AircraftHitRadius;
            Vector3 padding = Vector3.One * Mathf.Max(_maxHitExtent, bulletRadius);
            _actorGrid.Collect(b.PreviousPosition.Min(b.Position) - padding, b.PreviousPosition.Max(b.Position) + padding, _actorCandidates);
            foreach (int candidate in _actorCandidates)
            {
                ICombatActor target = _actorGrid[candidate];
                if (!target.CombatState.IsAlive || target.ActorId == b.OwnerId || target.TeamId == b.TeamId)
                {
                    continue;
                }

                float hitRadius = Mathf.Max(target.CombatHitRadius, bulletRadius);
                if (target.CombatState.AircraftClass == AircraftClassId.Colossus
                    ? HitsCarrier(b.PreviousPosition, b.Position, target)
                    : SegmentToPointDistanceSquared(b.PreviousPosition, b.Position, target.CombatPosition) <= hitRadius * hitRadius)
                {
                    ApplyDamageToActor(b.OwnerId, target, b.Damage, WeaponKind.Autocannon, target.CombatPosition);
                    hitEnemy = true;
                    break;
                }
            }

            if (hitEnemy || b.DistanceTraveled >= b.MaxRange)
            {
                _bullets.RemoveAt(i);
            }
        }
    }

    private void StepMissiles(float dt)
    {
        PhysicsDirectSpaceState3D? space = GetViewport()?.World3D?.DirectSpaceState;

        for (int i = _missiles.Count - 1; i >= 0; i--)
        {
            MissileInstance m = _missiles[i];
            if (!m.Active)
            {
                _missiles.RemoveAt(i);
                continue;
            }

            m.Age += dt;
            m.PreviousPosition = m.Position;

            // Proportional pursuit guidance toward locked target if target is alive and not radar-cloaked beyond visual range
            if (_actors.TryGetValue(m.TargetActorId, out ICombatActor? tgt) && tgt.CombatState.IsAlive)
            {
                Vector3 toTarget = tgt.CombatPosition - m.Position;
                float dist = toTarget.Length();
                if (!tgt.CombatState.IsStealthCloaked || dist <= StealthDetectionRangeMeters)
                {
                    float leadTime = Mathf.Clamp(dist / Mathf.Max(100.0f, m.Speed), 0.0f, 1.1f);
                    Vector3 interceptPoint = tgt.CombatPosition + tgt.CombatVelocity * (leadTime * 0.65f);
                    Vector3 desiredDir = (interceptPoint - m.Position).Normalized();

                    // If target pulls a hard high-G evasion outside 82 deg seeker gimbal, missile loses tracking!
                    if (m.Direction.Dot(desiredDir) > 0.14f)
                    {
                        m.Direction = RotateDirectionToward(m.Direction, desiredDir, m.TurnRateRad * dt);
                    }
                }
            }

            m.Position += m.Direction * (m.Speed * dt);

            if ((HasOcean && m.Position.Y <= 0.5f) || RayHitsTerrain(space, m.PreviousPosition, m.Position))
            {
                MissileDetonated?.Invoke(m.Position, false);
                _missiles.RemoveAt(i);
                continue;
            }

            bool detonated = false;
            Vector3 padding = Vector3.One * Mathf.Max(_maxHitExtent, m.ProximityRadius);
            _actorGrid.Collect(m.PreviousPosition.Min(m.Position) - padding, m.PreviousPosition.Max(m.Position) + padding, _actorCandidates);
            foreach (int candidate in _actorCandidates)
            {
                ICombatActor actor = _actorGrid[candidate];
                if (!actor.CombatState.IsAlive || actor.ActorId == m.OwnerId || actor.TeamId == m.TeamId)
                {
                    continue;
                }

                float hitRadius = Mathf.Max(actor.CombatHitRadius, m.ProximityRadius);
                if (actor.CombatState.AircraftClass == AircraftClassId.Colossus
                    ? HitsCarrier(m.PreviousPosition, m.Position, actor)
                    : SegmentToPointDistanceSquared(m.PreviousPosition, m.Position, actor.CombatPosition) <= hitRadius * hitRadius)
                {
                    ApplyDamageToActor(m.OwnerId, actor, m.Damage, WeaponKind.HomingMissile, actor.CombatPosition);
                    MissileDetonated?.Invoke(actor.CombatPosition, true);
                    detonated = true;
                    break;
                }
            }

            if (detonated || m.Age >= m.MaxLifetime)
            {
                if (!detonated)
                {
                    MissileDetonated?.Invoke(m.Position, false);
                }
                _missiles.RemoveAt(i);
            }
        }
    }

    public DamageEvent ApplyDamageToActor(
        int attackerId,
        ICombatActor victim,
        float rawDamage,
        WeaponKind weapon,
        Vector3 hitPoint,
        bool countHit = true)
    {
        CombatantState vst = victim.CombatState;
        if (!vst.IsAlive || vst.InvulnerableTimer > 0.0f)
        {
            return new DamageEvent(attackerId, victim.ActorId, weapon, 0, 0, false, false, hitPoint);
        }

        if (_actors.TryGetValue(attackerId, out ICombatActor? attacker))
        {
            if (weapon == WeaponKind.Autocannon || (weapon == WeaponKind.Laser && countHit)) attacker.CombatState.ShotsHit++;
            else if (weapon == WeaponKind.HomingMissile) attacker.CombatState.MissilesHit++;
        }

        float effectiveDamage = vst.IsShieldOvercharged ? rawDamage * 0.5f : rawDamage;
        vst.TimeSinceLastHit = 0.0f;

        float shieldBefore = vst.Shield;
        float shieldAbsorbed = Mathf.Min(vst.Shield, effectiveDamage);
        vst.Shield -= shieldAbsorbed;
        float remainingHullDamage = effectiveDamage - shieldAbsorbed;
        float shieldBreakThreshold = weapon == WeaponKind.Laser ? 0.01f : 0.5f;
        bool shieldJustBroke = shieldBefore > shieldBreakThreshold && vst.Shield <= 0.01f;

        vst.Health = Mathf.Max(0.0f, vst.Health - remainingHullDamage);
        bool destroyed = vst.Health <= 0.01f;

        if (destroyed)
        {
            DestroyActor(victim, attacker);
        }

        DamageEvent ev = new(
            attackerId,
            victim.ActorId,
            weapon,
            shieldAbsorbed,
            remainingHullDamage,
            shieldJustBroke,
            destroyed,
            hitPoint);

        DamageApplied?.Invoke(ev);
        return ev;
    }

    private void DestroyActor(ICombatActor victim, ICombatActor? attacker)
    {
        CombatantState state = victim.CombatState;
        state.IsAlive = false;
        state.RespawnTimer = Config.RespawnDelaySeconds;
        state.CandidateTargetId = -1;
        state.LockProgress01 = 0.0f;
        state.Deaths++;

        if (attacker != null && attacker.ActorId != victim.ActorId)
        {
            attacker.CombatState.Kills++;
        }

        victim.OnCombatDestroyed();
        ActorExploded?.Invoke(victim.ActorId, victim.CombatPosition);
    }

    private bool RayHitsTerrain(PhysicsDirectSpaceState3D? space, Vector3 from, Vector3 to)
    {
        if (space == null || from.IsEqualApprox(to))
        {
            return false;
        }

        // Godot reads the parameters synchronously. Each simulation owns its own query.
        PhysicsRayQueryParameters3D query = _terrainRayQuery ??= new() { CollisionMask = 1 };
        query.From = from;
        query.To = to;
        using Godot.Collections.Dictionary hit = space.IntersectRay(query);
        return hit.Count > 0;
    }

    private static Vector3 RotateDirectionToward(Vector3 current, Vector3 target, float maxRadiansDelta)
    {
        current = current.Normalized();
        target = target.Normalized();
        float dot = Mathf.Clamp(current.Dot(target), -1.0f, 1.0f);
        float angle = Mathf.Acos(dot);
        if (angle <= 0.0001f)
        {
            return target;
        }

        float t = Mathf.Min(1.0f, maxRadiansDelta / angle);
        Vector3 axis = current.Cross(target);
        if (axis.LengthSquared() < 0.00001f)
        {
            return current;
        }

        return current.Rotated(axis.Normalized(), angle * t).Normalized();
    }

    private static float SegmentToPointDistanceSquared(Vector3 a, Vector3 b, Vector3 p)
    {
        Vector3 ab = b - a;
        float lenSq = ab.LengthSquared();
        if (lenSq < 0.0001f)
        {
            return a.DistanceSquaredTo(p);
        }

        float t = Mathf.Clamp((p - a).Dot(ab) / lenSq, 0.0f, 1.0f);
        Vector3 closest = a + ab * t;
        return closest.DistanceSquaredTo(p);
    }

    private static bool HitsCarrier(Vector3 from, Vector3 to, ICombatActor carrier)
    {
        Basis inverse = carrier.CombatBasis.Inverse();
        Vector3 origin = inverse * (from - carrier.CombatPosition);
        Vector3 direction = inverse * (to - from);
        Vector3 minimum = new(-74, -20, -320), maximum = new(95, 120, 320);
        if (carrier is SurvivalCargoCarrier ship && ship.Kind != SurvivalConvoyKind.Colossus)
        {
            maximum = SurvivalCargoCarrier.HullSize(ship.Kind) * .5f;
            minimum = -maximum;
        }
        float near = 0, far = 1;
        for (int axis = 0; axis < 3; axis++)
        {
            if (Mathf.Abs(direction[axis]) < .00001f)
            {
                if (origin[axis] < minimum[axis] || origin[axis] > maximum[axis]) return false;
                continue;
            }
            float first = (minimum[axis] - origin[axis]) / direction[axis];
            float second = (maximum[axis] - origin[axis]) / direction[axis];
            near = Mathf.Max(near, Mathf.Min(first, second));
            far = Mathf.Min(far, Mathf.Max(first, second));
            if (near > far) return false;
        }
        return true;
    }
}
