using Godot;
using SkyBattle3D.Combat;
using SkyBattle3D.Flight;

namespace SkyBattle3D.Network;

internal sealed partial class MatchSession
{
    private const float EngagementSeconds = 22f;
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

    private readonly EscortSortie[] _escorts = new EscortSortie[CarrierDefinition.BayCount];
    private bool _carrierWasActive;
    private int _escortTargetId = -1;
    private float _escortAlertTime;
    private float _escortLaunchCooldown;
    private byte _dockedEscortMask;

    private void NoteCarrierAttack(DamageEvent damage)
    {
        if (damage.VictimId != SurvivalProtocol.ShipActorId || damage.VictimDestroyed ||
            (damage.ShieldAbsorbed <= 0f && damage.HullDamage <= 0f) ||
            _survival?.LiveCarrier is not { } carrier || EscortTarget(carrier, damage.AttackerId) == null)
            return;

        // Keep the current attacker while it is still a threat. Renew the alert on damage from that attacker.
        if (_escortAlertTime > 0f && _escortTargetId != damage.AttackerId &&
            EscortTarget(carrier, _escortTargetId) != null)
            return;

        _escortTargetId = damage.AttackerId;
        _escortAlertTime = EngagementSeconds;
    }

    private ServerPlayerAircraft? EscortTarget(SurvivalCargoCarrier carrier, int actorId)
    {
        int slotIndex = actorId - _slots[0].ActorId;
        if (slotIndex < 0 || slotIndex >= MaxHumanSlots ||
            _slots[slotIndex] is not { Peer: not null, HumanAircraft: { } pilot } ||
            !pilot.CombatState.IsAlive || pilot.CombatPosition.DistanceSquaredTo(carrier.CombatPosition) >
                SurvivalProtocol.CarrierDefenseRadius * SurvivalProtocol.CarrierDefenseRadius)
            return null;

        return pilot;
    }

    // Runs on the match thread, outside the combat actor iteration that raised the damage event.
    private bool StepCarrierDefense(float dt)
    {
        byte previousDocked = _dockedEscortMask;
        _dockedEscortMask = 0;
        bool rosterChanged = false;
        if (_survival?.LiveCarrier is not { } carrier)
        {
            if (!_carrierWasActive) return false;
            _carrierWasActive = false;
            _escortTargetId = -1;
            _escortAlertTime = 0f;
            _escortLaunchCooldown = 0f;
            for (int bay = 0; bay < _escorts.Length; bay++)
            {
                RoomSlot slot = _slots[MaxHumanSlots + bay];
                if (slot.BotAircraft == null) continue;
                RemoveEscort(slot);
                rosterChanged = true;
            }
        }
        else
        {
            if (!_carrierWasActive)
            {
                System.Array.Clear(_escorts);
                _carrierWasActive = true;
            }

            ServerPlayerAircraft? target = null;
            if (_escortAlertTime > 0f)
            {
                _escortAlertTime -= dt;
                if (_escortAlertTime > 0f) target = EscortTarget(carrier, _escortTargetId);
                if (target == null) _escortAlertTime = 0f;
            }

            _escortLaunchCooldown = Mathf.Max(0f, _escortLaunchCooldown - dt);
            for (int bay = 0; bay < _escorts.Length; bay++)
            {
                RoomSlot slot = _slots[MaxHumanSlots + bay];
                ref EscortSortie sortie = ref _escorts[bay];
                sortie.Elapsed += dt;
                if (sortie.Phase == EscortPhase.Docked)
                {
                    if (target != null && _escortLaunchCooldown <= 0f)
                    {
                        SpawnEscort(slot, carrier, bay);
                        _escortLaunchCooldown = 0.35f;
                        sortie = new EscortSortie { Phase = EscortPhase.Launching };
                        rosterChanged = true;
                    }
                    else
                    {
                        _dockedEscortMask |= (byte)(1 << bay);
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
                    else if (StepEscort(carrier, bot, bay, ref sortie, target, dt))
                    {
                        RemoveEscort(slot);
                        sortie = default;
                        _dockedEscortMask |= (byte)(1 << bay);
                        rosterChanged = true;
                    }
                }
            }
        }

        if (rosterChanged) BroadcastRoster();
        return rosterChanged || previousDocked != _dockedEscortMask;
    }

    private void SpawnEscort(RoomSlot slot, SurvivalCargoCarrier carrier, int bay)
    {
        string callsign = $"Colossus Escort {bay + 1}";
        BotAircraft bot = CreateLightweightServerBot(callsign, collisionLayer: 0, throttleCap: 0.56f);
        bot.Name = $"ColossusEscort{bay + 1}";
        bot.AllowAutoRespawnOnDeath = false;
        bot.RestrictedLockTargetId = -1;
        _node.AddChild(bot);
        bot.Initialize(_combatSim, null, slot.ActorId, callsign,
            carrier.GlobalTransform * CarrierDefinition.StarboardBayPose(bay), carrier.GlobalPosition,
            allowAttack: false, teamId: slot.TeamId, slotIndex: bay);
        bot.SetPhysicsProcess(false);
        bot.Velocity = carrier.Velocity;
        bot.Flight.CurrentSpeed = bot.Velocity.Length();
        bot.CombatState.InvulnerableTimer = LaunchSeconds + 0.1f;
        bot.AddCollisionExceptionWith(carrier);
        for (int lane = 0; lane < _escorts.Length; lane++)
        {
            if (_slots[MaxHumanSlots + lane].BotAircraft is not { } other) continue;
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
        ServerPlayerAircraft? target, float dt)
    {
        Transform3D berth = CarrierDefinition.StarboardBayPose(bay);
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
            bot.GlobalPosition.DistanceTo(carrier.GlobalPosition) < SurvivalProtocol.CarrierDefenseRadius - 120f)
        {
            bot.RestrictedLockTargetId = target.ActorId;
            sortie.MissileCooldown -= dt;
            Vector3 separation = target.GlobalPosition - bot.GlobalPosition;
            float range = separation.Length();
            Vector3 direction = separation.Normalized();
            Vector3 lead = separation + target.Velocity * Mathf.Min(range / 600f, 0.6f);
            Vector3 formation = carrier.GlobalBasis.Z * ((bay - 1) * 85f);
            Vector3 velocity = target.Velocity + direction * Mathf.Clamp((range - 235f) * 0.65f, -90f, 135f) + formation;
            MoveEscort(carrier, bot, velocity, lead, dt);
            if (range > 50f && range < 650f && (-bot.GlobalBasis.Z).Dot(lead.Normalized()) > 0.98f)
                _combatSim.TryFireGun(bot.ActorId);
            if (sortie.MissileCooldown <= 0f && range < 1100f &&
                bot.CombatState.CandidateTargetId == target.ActorId && _combatSim.TryFireMissile(bot.ActorId))
                sortie.MissileCooldown = 4f;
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
                MoveEscort(carrier, bot, carrier.Velocity + (toExit * 1.4f).LimitLength(155f), toExit, dt);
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

    private void MoveEscort(SurvivalCargoCarrier carrier, BotAircraft bot, Vector3 velocity, Vector3 look, float dt)
    {
        if (look.LengthSquared() > 0.01f)
        {
            Vector3 direction = look.Normalized();
            Vector3 up = Mathf.Abs(direction.Dot(Vector3.Up)) > 0.99f ? Vector3.Forward : Vector3.Up;
            bot.GlobalBasis = bot.GlobalBasis.Slerp(Basis.LookingAt(direction, up), 1f - Mathf.Exp(-3.5f * dt));
        }
        bot.Velocity = bot.Velocity.MoveToward(velocity.LimitLength(300f), 210f * dt);
        bot.MoveAndSlide();
        Vector3 offset = bot.GlobalPosition - carrier.GlobalPosition;
        Vector3 contained = offset.LimitLength(SurvivalProtocol.CarrierDefenseRadius);
        if (offset != contained) bot.GlobalPosition = carrier.GlobalPosition + contained;
        bot.Flight.CurrentSpeed = bot.Velocity.Length();
        _combatSim.ResolveFlightCollision(bot, hitWater: false);
    }
}
