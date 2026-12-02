using System;
using System.Linq;
using Godot;
using SkyBattle3D.Combat;
using SkyBattle3D.Flight;

namespace SkyBattle3D.Network;

/// <summary>Owns the managed, server-authoritative pilot layers for one Survival world.</summary>
internal sealed class SurvivalBotDirector(CombatSimulation combat) : IDisposable
{
    private sealed class Layer(SurvivalBotLayer settings)
    {
        internal readonly SurvivalBotLayer Settings = settings;
        internal readonly Vector3 Center = Anchor(settings);
        internal readonly BotAircraft?[] Bots = new BotAircraft?[settings.Count];
        internal readonly double[] RespawnAt = new double[settings.Count];
        internal readonly int[] LastAttacker = new int[settings.Count];
        internal readonly double[] AttackedAt = new double[settings.Count];
    }

    private const int MaxBotsPerTarget = 3;
    private const float DecisionInterval = .28f;
    private readonly Layer?[] _layers = new Layer?[SurvivalBotPlan.MaxLayers];
    private readonly SurvivalBotPose[] _nearby = new SurvivalBotPose[SurvivalBotPlan.MaxActiveBots];
    private readonly int[] _assigned = new int[SurvivalProtocol.MaxPilots];
    private SurvivalBotPlan? _plan;
    private double _clock;
    private double _nextDecision;
    internal string? Revision => _plan?.Revision;
    internal int ActiveCount { get; private set; }

    internal void Use(SurvivalBotPlan plan)
    {
        if (ReferenceEquals(_plan, plan)) return;
        _plan = plan;
        for (int i = 0; i < _layers.Length; i++)
        {
            var settings = Array.Find(plan.Layers, layer => layer.Id == i + 1 && layer.Enabled);
            Layer? current = _layers[i];
            if (current?.Settings == settings) continue;
            if (current != null)
                for (int lane = 0; lane < current.Bots.Length; lane++) Remove(current, lane);
            _layers[i] = settings == null ? null : new Layer(settings);
        }
        _nextDecision = 0;
    }

    internal void Step(float dt, ReadOnlySpan<ServerPlayerAircraft> pilots)
    {
        _clock += dt;
        int spawnBudget = 2;
        foreach (var layer in _layers)
        {
            if (layer == null) continue;
            for (int lane = 0; lane < layer.Bots.Length; lane++)
            {
                var bot = layer.Bots[lane];
                if (bot != null && (!bot.CombatState.IsAlive || pilots.Length == 0))
                {
                    Remove(layer, lane);
                    if (pilots.Length > 0) layer.RespawnAt[lane] = _clock + layer.Settings.RespawnSeconds;
                }
                if (spawnBudget > 0 && layer.Bots[lane] == null && pilots.Length > 0 && _clock >= layer.RespawnAt[lane])
                {
                    Spawn(layer, lane);
                    spawnBudget--;
                }
            }
        }

        if (pilots.IsEmpty || _clock < _nextDecision) return;
        _nextDecision = _clock + DecisionInterval;
        Array.Clear(_assigned);
        foreach (var layer in _layers)
        {
            if (layer == null) continue;
            for (int lane = 0; lane < layer.Bots.Length; lane++)
                if (layer.Bots[lane] is { } bot) ChooseOpponent(layer, lane, bot, pilots);
        }
    }

    private void ChooseOpponent(Layer layer, int lane, BotAircraft bot, ReadOnlySpan<ServerPlayerAircraft> pilots)
    {
        int chosen = -1;
        float best = float.PositiveInfinity;
        float radiusSquared = layer.Settings.EngagementRadius * layer.Settings.EngagementRadius;
        if (bot.GlobalPosition.DistanceSquaredTo(bot.PatrolAnchor) > radiusSquared)
        {
            bot.SetSurvivalOpponent(null);
            return;
        }
        int aggressor = _clock - layer.AttackedAt[lane] <= 10 ? layer.LastAttacker[lane] : 0;
        for (int index = 0; index < pilots.Length; index++)
        {
            var pilot = pilots[index];
            if (_assigned[index] >= MaxBotsPerTarget || !pilot.CombatState.IsAlive ||
                pilot.CombatState.InvulnerableTimer > 0 || pilot.CombatPosition.Y < SurvivalMapLayout.ScoutPatrolFloor ||
                pilot.CombatPosition.DistanceSquaredTo(bot.PatrolAnchor) > radiusSquared) continue;
            float distance = bot.CombatPosition.DistanceSquaredTo(pilot.CombatPosition);
            if (distance > (pilot.CombatState.IsStealthCloaked ? 160f * 160f : radiusSquared)) continue;
            float threat = pilot.ActorId == aggressor ? distance * .55f : distance;
            if (bot.RestrictedLockTargetId == pilot.ActorId) threat *= .8f;
            if (threat >= best) continue;
            best = threat;
            chosen = index;
        }
        if (chosen >= 0) _assigned[chosen]++;
        bot.SetSurvivalOpponent(chosen >= 0 ? pilots[chosen] : null);
    }

    internal int NoteAttack(DamageEvent damage)
    {
        if (!TryGetLane(damage.VictimId, out var layer, out var lane) || combat.GetActor(damage.AttackerId) is not ServerPlayerAircraft ||
            (damage.HullDamage <= 0 && damage.ShieldAbsorbed <= 0)) return 0;
        layer.LastAttacker[lane] = damage.AttackerId;
        layer.AttackedAt[lane] = _clock;
        return damage.VictimDestroyed ? layer.Settings.Reward : 0;
    }

    private bool TryGetLane(int actorId, out Layer layer, out int lane)
    {
        int index = actorId - SurvivalBotProtocol.FirstActorId;
        lane = index % SurvivalBotPlan.MaxPerLayer;
        layer = SurvivalBotProtocol.OwnsActor(actorId) ? _layers[index / SurvivalBotPlan.MaxPerLayer]! : null!;
        return layer != null && lane < layer.Bots.Length && layer.Bots[lane] != null;
    }

    private void Spawn(Layer layer, int lane)
    {
        var tuning = layer.Settings;
        var anchor = layer.Center + Vector3.Up * (lane * 34f);
        float heading = lane * Mathf.Tau / tuning.Count;
        Vector3 offset = new(Mathf.Cos(heading), 0, Mathf.Sin(heading));
        Vector3 forward = offset.Cross(Vector3.Up);
        string callsign = SurvivalBotProtocol.Callsign(tuning.Level, tuning.Skin);
        BotAircraft bot = new()
        {
            Name = $"SurvivalPilot_{tuning.Id}_{lane + 1}", CollisionLayer = 4, CollisionMask = 1,
            MotionMode = CharacterBody3D.MotionModeEnum.Floating, AllowAutoRespawnOnDeath = false,
            CruiseThrottleCap = .74f, PatrolRadius = 700f
        };
        bot.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new Vector3(8.5f, 2.5f, 9.5f) } });
        var parent = combat.GetParent();
        Transform3D spawn = new(Basis.LookingAt(forward), anchor + offset * 700f);
        bot.Transform = parent is Node3D world ? world.GlobalTransform.AffineInverse() * spawn : spawn;
        parent.AddChild(bot);
        int actorId = SurvivalBotProtocol.FirstActorId + (tuning.Id - 1) * SurvivalBotPlan.MaxPerLayer + lane;
        bot.Initialize(combat, null, actorId, callsign,
            spawn, anchor, allowAttack: true, teamId: SurvivalBotProtocol.TeamId, slotIndex: lane);
        bot.ConfigureSurvivalPilot(tuning);
        bot.SetPhysicsProcess(false);
        layer.LastAttacker[lane] = 0;
        layer.Bots[lane] = bot;
        ActiveCount++;
    }

    internal void StepFlight(float dt)
    {
        foreach (var layer in _layers)
            if (layer != null)
                foreach (var bot in layer.Bots)
                    bot?._PhysicsProcess(dt);
    }

    private void Remove(Layer layer, int lane)
    {
        if (layer.Bots[lane] is not { } bot) return;
        combat.RemoveProjectilesForActor(bot.ActorId);
        combat.UnregisterActor(bot.ActorId);
        bot.CollisionLayer = 0;
        bot.QueueFree();
        layer.Bots[lane] = null;
        ActiveCount--;
    }

    internal byte[] Snapshot(uint tick, Vector3 observer)
    {
        const float radiusSq = SurvivalProtocol.CombatInterestRadius * SurvivalProtocol.CombatInterestRadius;
        int count = 0;
        foreach (var layer in _layers)
        {
            if (layer == null) continue;
            foreach (var bot in layer.Bots)
            {
                if (bot is not { CombatState.IsAlive: true } || bot.GlobalPosition.DistanceSquaredTo(observer) > radiusSq) continue;
                var state = bot.CombatState;
                var config = layer.Settings;
                _nearby[count++] = new((byte)(bot.ActorId - SurvivalBotProtocol.FirstActorId), config.Skin, (byte)config.Level,
                    bot.GlobalPosition, bot.GlobalBasis.GetRotationQuaternion(), bot.Velocity,
                    (ushort)Mathf.Ceil(state.Health), (ushort)state.MaxHealth, (ushort)Mathf.Ceil(state.Shield), (ushort)state.MaxShield);
            }
        }
        return SurvivalBotProtocol.Write(tick, _nearby.AsSpan(0, count));
    }

    internal SurvivalBotLayerStatus[]? Status()
    {
        if (_plan == null) return null;
        return _plan.Layers.Select(config =>
        {
            Layer? layer = _layers[config.Id - 1];
            Vector3 anchor = layer?.Center ?? Anchor(config);
            return new SurvivalBotLayerStatus(config.Id, layer?.Bots.Count(bot => bot is { CombatState.IsAlive: true }) ?? 0,
                new(anchor.X, anchor.Z));
        }).ToArray();
    }

    private static Vector3 Anchor(SurvivalBotLayer config)
    {
        var zone = SurvivalMapLayout.DispatchZones.First(zone => zone.Id == config.Zone);
        float angle = config.Id * 2.39996f;
        return new(zone.Center.X + MathF.Cos(angle) * 1050f,
            SurvivalMapLayout.CruiseAltitude + 100 + (config.Id % 3) * 180,
            zone.Center.Z + MathF.Sin(angle) * 1050f);
    }

    public void Dispose()
    {
        foreach (var layer in _layers)
            if (layer != null)
                for (int lane = 0; lane < layer.Bots.Length; lane++) Remove(layer, lane);
    }
}
