using Godot;
using SkyBattle3D.Combat;
using SkyBattle3D.Flight;

namespace SkyBattle3D.Network;

internal sealed partial class MatchSession
{
    private const float LaunchSeconds = 1.5f;
    private const float RecoverySeconds = 1.6f;
    private const float LaunchDistance = 180f;
    private const float LaunchRise = 45f;

    private enum EscortPhase { Docked, Launching, Engaging, Returning, Recovering, Lost }

    private struct EscortSortie
    {
        public EscortPhase Phase;
        public float Elapsed;
        public float MissileCooldown;
        public Transform3D RecoveryStart;
    }

    private sealed class ConvoyDefense
    {
        internal readonly EscortSortie[] Sorties = new EscortSortie[SurvivalTuning.MaxEscortsPerConvoy];
        internal bool CarrierWasActive;
        internal int TargetId = -1;
        internal float AlertTime;
        internal float LaunchCooldown;
    }

    private readonly ConvoyDefense[] _defenses = System.Array.ConvertAll(
        System.Enum.GetValues<SurvivalConvoyKind>(), _ => new ConvoyDefense());
    private readonly byte[] _dockedEscortMasks = new byte[SurvivalProtocol.ConvoyCount];

    private RoomSlot EscortSlot(int convoy, int bay) =>
        _slots[MaxHumanSlots + convoy * SurvivalTuning.MaxEscortsPerConvoy + bay];

    private void NoteCarrierAttack(DamageEvent damage)
    {
        int index = damage.VictimId - SurvivalProtocol.ConvoyActorId(SurvivalConvoyKind.Colossus);
        if (_survival == null || index < 0 || index >= _defenses.Length || damage.VictimDestroyed ||
            (damage.ShieldAbsorbed <= 0f && damage.HullDamage <= 0f) ||
            _survival.LiveCarrier(index) is not { } carrier)
            return;
        var tuning = _survival.Escort(index);
        if (tuning.Count == 0 || EscortTarget(carrier, damage.AttackerId, tuning) == null) return;
        ConvoyDefense defense = _defenses[index];
        if (defense.AlertTime > 0f && defense.TargetId != damage.AttackerId &&
            EscortTarget(carrier, defense.TargetId, tuning) != null)
            return;

        defense.TargetId = damage.AttackerId;
        defense.AlertTime = tuning.AlertSeconds;
    }

    private ServerPlayerAircraft? EscortTarget(SurvivalCargoCarrier carrier, int actorId, SurvivalEscortTuning tuning)
    {
        int slotIndex = actorId - _slots[0].ActorId;
        if (slotIndex < 0 || slotIndex >= MaxHumanSlots ||
            _slots[slotIndex] is not { Peer: not null, HumanAircraft: { } pilot } ||
            !pilot.CombatState.IsAlive || pilot.CombatPosition.DistanceSquaredTo(carrier.CombatPosition) >
                tuning.DefenseRadius * tuning.DefenseRadius)
            return null;

        return pilot;
    }

    // Runs on the match thread, outside the combat actor iteration that raised the damage event.
    private bool StepCarrierDefense(float dt)
    {
        bool changed = false, rosterChanged = false;
        for (int i = 0; i < _defenses.Length; i++)
            changed |= StepConvoyDefense(i, dt, ref rosterChanged);
        if (rosterChanged) BroadcastRoster();
        return changed || rosterChanged;
    }

    private bool StepConvoyDefense(int index, float dt, ref bool rosterChanged)
    {
        ConvoyDefense defense = _defenses[index];
        var tuning = _survival!.Escort(index);
        byte previousDocked = _dockedEscortMasks[index];
        _dockedEscortMasks[index] = 0;
        if (_survival.LiveCarrier(index) is not { } carrier)
        {
            if (!defense.CarrierWasActive) return false;
            defense.CarrierWasActive = false;
            defense.TargetId = -1;
            defense.AlertTime = 0f;
            defense.LaunchCooldown = 0f;
            for (int bay = 0; bay < tuning.Count; bay++)
            {
                RoomSlot slot = EscortSlot(index, bay);
                if (slot.BotAircraft == null) continue;
                RemoveEscort(slot);
                rosterChanged = true;
            }
        }
        else
        {
            if (!defense.CarrierWasActive)
            {
                System.Array.Clear(defense.Sorties);
                defense.CarrierWasActive = true;
            }

            ServerPlayerAircraft? target = null;
            if (defense.AlertTime > 0f)
            {
                defense.AlertTime -= dt;
                if (defense.AlertTime > 0f) target = EscortTarget(carrier, defense.TargetId, tuning);
                if (target == null) defense.AlertTime = 0f;
            }

            defense.LaunchCooldown = Mathf.Max(0f, defense.LaunchCooldown - dt);
            for (int bay = 0; bay < tuning.Count; bay++)
            {
                RoomSlot slot = EscortSlot(index, bay);
                ref EscortSortie sortie = ref defense.Sorties[bay];
                sortie.Elapsed += dt;
                if (sortie.Phase == EscortPhase.Docked)
                {
                    if (target != null && defense.LaunchCooldown <= 0f)
                    {
                        SpawnEscort(slot, carrier, bay, tuning);
                        defense.LaunchCooldown = 0.35f;
                        sortie = new EscortSortie { Phase = EscortPhase.Launching };
                        rosterChanged = true;
                    }
                    else
                    {
                        _dockedEscortMasks[index] |= (byte)(1 << bay);
                    }
                }
                else if (slot.BotAircraft is { } bot)
                {
                    if (!bot.CombatState.IsAlive)
                    {
                        RemoveEscort(slot);
                        sortie.Phase = EscortPhase.Lost;
                        rosterChanged = true;
                    }
                    else if (StepEscort(carrier, bot, bay, ref sortie, target, tuning, dt))
                    {
                        RemoveEscort(slot);
                        sortie = default;
                        _dockedEscortMasks[index] |= (byte)(1 << bay);
                        rosterChanged = true;
                    }
                }
            }
        }

        return previousDocked != _dockedEscortMasks[index];
    }

    private void SpawnEscort(RoomSlot slot, SurvivalCargoCarrier carrier, int bay, SurvivalEscortTuning tuning)
    {
        string callsign = $"{carrier.DisplayName} Escort {bay + 1}";
        BotAircraft bot = CreateLightweightServerBot(callsign, collisionLayer: 0, throttleCap: 0.56f);
        bot.Name = $"Convoy{carrier.Kind}Escort{bay + 1}";
        bot.AllowAutoRespawnOnDeath = false;
        bot.RestrictedLockTargetId = -1;
        _node.AddChild(bot);
        bot.Initialize(_combatSim, null, slot.ActorId, callsign,
            carrier.GlobalTransform * SurvivalNpcModels.Berth(carrier.Kind, bay), carrier.GlobalPosition,
            allowAttack: false, teamId: slot.TeamId, slotIndex: bay);
        var spec = AircraftCatalog.Get(AircraftClassId.FalconX) with
        {
            MaxHealth = tuning.Health, MaxShield = tuning.Shield, GunDamage = tuning.GunDamage,
            GunFireInterval = tuning.GunInterval, MaxMissileCharges = tuning.MissileCount,
            MissileLockAcquireSeconds = tuning.MissileLockSeconds
        };
        bot.CombatState.ApplyAircraftSpec(spec, LaunchSeconds + .1f, clearStats: true);
        bot.SetPhysicsProcess(false);
        bot.Velocity = carrier.Velocity;
        bot.Flight.CurrentSpeed = bot.Velocity.Length();
        bot.CombatState.InvulnerableTimer = LaunchSeconds + 0.1f;
        bot.AddCollisionExceptionWith(carrier);
        for (int lane = 0; lane < tuning.Count; lane++)
        {
            if (EscortSlot((int)carrier.Kind, lane).BotAircraft is not { } other) continue;
            bot.AddCollisionExceptionWith(other);
            other.AddCollisionExceptionWith(bot);
        }
        slot.BotAircraft = bot;
        slot.Callsign = callsign;
        _activeBots.Add(bot);
    }

    private void RemoveEscort(RoomSlot slot)
    {
        _combatSim.RemoveProjectilesForActor(slot.ActorId);
        RemoveBotFromSlot(slot);
    }

    private bool StepEscort(SurvivalCargoCarrier carrier, BotAircraft bot, int bay, ref EscortSortie sortie,
        ServerPlayerAircraft? target, SurvivalEscortTuning tuning, float dt)
    {
        Transform3D berth = SurvivalNpcModels.Berth(carrier.Kind, bay);
        Vector3 exit = berth.Origin + new Vector3(LaunchDistance, LaunchRise, 0f);
        if (sortie.Phase == EscortPhase.Launching)
        {
            float progress = Mathf.Clamp(sortie.Elapsed / LaunchSeconds, 0f, 1f);
            Vector3 offset = new(LaunchDistance * progress, LaunchRise * progress * progress, 0f);
            SetEscortBayPose(carrier, bot, new Transform3D(berth.Basis, berth.Origin + offset), dt);
            if (progress >= 1f)
            {
                sortie.Phase = target == null ? EscortPhase.Returning : EscortPhase.Engaging;
                bot.CollisionLayer = 4;
            }
            return false;
        }

        if (sortie.Phase == EscortPhase.Engaging && target != null &&
            bot.GlobalPosition.DistanceTo(carrier.GlobalPosition) < tuning.DefenseRadius - 120f)
        {
            bot.RestrictedLockTargetId = target.ActorId;
            sortie.MissileCooldown -= dt;
            Vector3 separation = target.GlobalPosition - bot.GlobalPosition;
            float range = separation.Length();
            Vector3 direction = separation.Normalized();
            Vector3 lead = separation + target.Velocity * Mathf.Min(range / 600f, 0.6f);
            Vector3 formation = carrier.GlobalBasis.Z * ((bay - 1) * 85f);
            Vector3 velocity = target.Velocity + direction * Mathf.Clamp((range - 235f) * 0.65f, -90f, 135f) + formation;
            MoveEscort(carrier, bot, velocity, lead, tuning, dt);
            if (range > 50f && tuning.GunDamage > 0 && range < tuning.GunRange && (-bot.GlobalBasis.Z).Dot(lead.Normalized()) > 0.98f)
                _combatSim.TryFireGun(bot.ActorId, maxRangeOverride: tuning.GunRange);
            if (sortie.MissileCooldown <= 0f && range < 1100f && tuning.MissileDamage > 0 &&
                bot.CombatState.CandidateTargetId == target.ActorId && _combatSim.TryFireMissile(bot.ActorId, tuning.MissileDamage))
                sortie.MissileCooldown = tuning.MissileCooldown;
            return false;
        }

        if (sortie.Phase != EscortPhase.Recovering)
        {
            sortie.Phase = EscortPhase.Returning;
            bot.RestrictedLockTargetId = -1;
            bot.CombatState.CandidateTargetId = -1;
            bot.CombatState.LockProgress01 = 0f;
            Vector3 toExit = carrier.ToGlobal(exit) - bot.GlobalPosition;
            // Match the carrier's velocity before switching to a carrier-relative docking path.
            if (toExit.LengthSquared() > 65f * 65f || (bot.Velocity - carrier.Velocity).LengthSquared() > 80f * 80f)
            {
                MoveEscort(carrier, bot, carrier.Velocity + (toExit * 1.4f).LimitLength(155f), toExit, tuning, dt);
                return false;
            }
            sortie.Phase = EscortPhase.Recovering;
            sortie.Elapsed = 0f;
            sortie.RecoveryStart = carrier.GlobalTransform.AffineInverse() * bot.GlobalTransform;
            bot.CollisionLayer = 0;
        }

        float recovery = Mathf.Clamp(sortie.Elapsed / RecoverySeconds, 0f, 1f);
        bot.CombatState.InvulnerableTimer = Mathf.Max(bot.CombatState.InvulnerableTimer, 0.1f);
        SetEscortBayPose(carrier, bot, sortie.RecoveryStart.InterpolateWith(berth, Mathf.SmoothStep(0f, 1f, recovery)), dt);
        return recovery >= 1f;
    }

    private static void SetEscortBayPose(SurvivalCargoCarrier carrier, BotAircraft bot, Transform3D local, float dt)
    {
        Transform3D pose = carrier.GlobalTransform * local;
        bot.Velocity = (pose.Origin - bot.GlobalPosition) / dt;
        bot.GlobalTransform = pose;
        bot.Flight.CurrentSpeed = bot.Velocity.Length();
    }

    private void MoveEscort(SurvivalCargoCarrier carrier, BotAircraft bot, Vector3 velocity, Vector3 look, SurvivalEscortTuning tuning, float dt)
    {
        if (look.LengthSquared() > 0.01f)
        {
            Vector3 direction = look.Normalized();
            Vector3 up = Mathf.Abs(direction.Dot(Vector3.Up)) > 0.99f ? Vector3.Forward : Vector3.Up;
            Quaternion current = bot.GlobalBasis.GetRotationQuaternion().Normalized();
            Quaternion next = Basis.LookingAt(direction, up).GetRotationQuaternion().Normalized();
            bot.GlobalBasis = new Basis(current.Slerp(next, 1f - Mathf.Exp(-3.5f * dt)).Normalized());
        }
        bot.Velocity = bot.Velocity.MoveToward(velocity.LimitLength(tuning.Speed), 210f * dt);
        bot.MoveAndSlide();
        Vector3 offset = bot.GlobalPosition - carrier.GlobalPosition;
        Vector3 contained = offset.LimitLength(tuning.DefenseRadius);
        if (offset != contained) bot.GlobalPosition = carrier.GlobalPosition + contained;
        bot.Flight.CurrentSpeed = bot.Velocity.Length();
        _combatSim.ResolveFlightCollision(bot, hitWater: false);
    }
}
