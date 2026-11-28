using Godot;

namespace SkyBattle3D.Combat;

/// <summary>Runs on the authoritative simulation for both offline play and online aircraft.</summary>
internal sealed class HeavyLaserCycle
{
    public LaserFirePhase Phase { get; private set; }
    public float Elapsed { get; private set; }
    public LaserBeamSample? Sample { get; private set; }
    private int _targetId = -1;
    private float _cooldown;
    private bool _requiresRelease;

    public bool Step(bool held, float dt, ICombatActor shooter, CombatSimulation combat, RayCast3D ray, HeavyAircraftTuning tuning)
    {
        _cooldown = Mathf.Max(0, _cooldown - dt);
        if (!held) _requiresRelease = false;
        if (!combat.WeaponsEnabled || !shooter.CombatState.IsAlive)
        {
            Reset();
            return false;
        }
        Elapsed += dt;
        if (Phase == LaserFirePhase.Firing)
        {
            if (Elapsed >= tuning.PulseSeconds) Enter(LaserFirePhase.Cooldown);
            else if (combat.GetActor(_targetId) is { } tracked && tracked.CombatState.IsAlive)
                Sample = new(shooter.ActorId, Phase, Elapsed, ray.GlobalPosition, tracked.CombatPosition, -shooter.CombatBasis.Z);
            return false;
        }
        if (Phase == LaserFirePhase.Cooldown)
        {
            if (Elapsed >= LaserFireCycle.FadeSeconds) Enter(LaserFirePhase.Idle);
            else if (Sample is { } last) Sample = last with { Phase = Phase, Elapsed = Elapsed };
            return false;
        }
        if (!held || _cooldown > 0 || _requiresRelease)
        {
            Enter(LaserFirePhase.Idle);
            return false;
        }

        ICombatActor? target = combat.FindHeavyLaserTarget(shooter, ray, tuning.RangeMeters);
        if (target == null)
        {
            Enter(LaserFirePhase.Idle);
            _targetId = -1;
            return false;
        }
        if (Phase != LaserFirePhase.Charging || _targetId != target.ActorId)
        {
            _targetId = target.ActorId;
            Enter(LaserFirePhase.Charging);
        }
        Sample = new(shooter.ActorId, Phase, Elapsed, ray.GlobalPosition, target.CombatPosition, Vector3.Zero);
        if (Elapsed + .00001f < tuning.LockSeconds) return false;

        // Selection and line-of-sight are checked again on the same tick as the hit.
        Enter(LaserFirePhase.Firing);
        _cooldown = tuning.CooldownSeconds;
        _requiresRelease = true;
        Vector3 normal = (ray.GlobalPosition - target.CombatPosition).Normalized();
        Sample = new(shooter.ActorId, Phase, 0, ray.GlobalPosition, target.CombatPosition, normal);
        combat.BeginLaser(shooter);
        combat.ApplyLaserDamage(shooter, target, combat.Config.MissileDamage * tuning.RocketDamageMultiplier,
            target.CombatPosition, countHit: true);
        return true;
    }

    public void Reset()
    {
        _cooldown = 0;
        _requiresRelease = false;
        _targetId = -1;
        Enter(LaserFirePhase.Idle);
    }

    private void Enter(LaserFirePhase phase)
    {
        if (Phase == phase) return;
        Phase = phase;
        Elapsed = 0;
        if (phase == LaserFirePhase.Idle) Sample = null;
        else if (Sample is { } last) Sample = last with { Phase = phase, Elapsed = 0 };
    }
}
