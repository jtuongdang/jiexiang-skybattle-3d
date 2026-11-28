using Godot;
using SkyBattle3D.Flight;

namespace SkyBattle3D.Combat;

public readonly record struct TitanclawReactorSnapshot(
    float Dominion, float DominionCooldown, float Crown, float CrownCooldown, float Singularity, float SingularityCooldown);

public sealed class TitanclawReactorState
{
    public TitanclawReactorSnapshot Timers { get; set; }
    private float _nextPulse;

    public bool Activate(TitanclawAbility ability, FlightState flight, float dominionDuration, float dominionCooldown)
    {
        var spec = TitanclawDefinition.Ability(ability);
        if (ability == TitanclawAbility.Dominion)
            spec = spec with { Duration = dominionDuration, Cooldown = dominionCooldown };
        float remaining = ability switch
        {
            TitanclawAbility.Dominion => Timers.DominionCooldown,
            TitanclawAbility.Crown => Timers.CrownCooldown,
            _ => Timers.SingularityCooldown
        };
        if (remaining > 0f || flight.BoostEnergy < spec.Cost) return false;

        flight.BoostEnergy -= spec.Cost;
        Timers = ability switch
        {
            TitanclawAbility.Dominion => Timers with { Dominion = spec.Duration, DominionCooldown = spec.Cooldown },
            TitanclawAbility.Crown => Timers with { Crown = spec.Duration, CrownCooldown = spec.Cooldown },
            _ => Timers with { Singularity = spec.Duration, SingularityCooldown = spec.Cooldown }
        };
        if (ability == TitanclawAbility.Dominion) _nextPulse = 0.25f;
        return true;
    }

    public (bool DominionPulse, bool SingularityRelease) Step(float dt)
    {
        float previousSingularity = Timers.Singularity;
        Timers = new(
            Decay(Timers.Dominion, dt), Decay(Timers.DominionCooldown, dt),
            Decay(Timers.Crown, dt), Decay(Timers.CrownCooldown, dt),
            Decay(Timers.Singularity, dt), Decay(Timers.SingularityCooldown, dt));

        _nextPulse -= dt;
        bool pulse = Timers.Dominion > 0f && _nextPulse <= 0f;
        if (pulse) _nextPulse = TitanclawDefinition.DominionInterval;
        return (pulse, previousSingularity > TitanclawDefinition.SingularityRelease &&
            Timers.Singularity <= TitanclawDefinition.SingularityRelease);
    }

    private static float Decay(float time, float dt) => Mathf.Max(0f, time - dt);
}
