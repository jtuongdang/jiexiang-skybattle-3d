using Godot;

namespace SkyBattle3D.Combat;

public enum LaserFirePhase : byte
{
    Idle,
    Charging,
    Firing,
    Cooldown
}

internal sealed class LaserFireCycle
{
    internal const float FadeSeconds = 0.12f;

    public LaserFirePhase Phase { get; private set; }
    public float Elapsed { get; private set; }
    private bool _requiresRelease;

    public float Step(bool held, float dt, float chargeSeconds, float maxDuration)
    {
        float previousElapsed = Elapsed;
        Elapsed += dt;
        switch (Phase)
        {
            case LaserFirePhase.Idle:
                if (!held) _requiresRelease = false;
                else if (!_requiresRelease) Enter(LaserFirePhase.Charging);
                break;
            case LaserFirePhase.Charging:
                if (!held) Enter(LaserFirePhase.Cooldown);
                else if (Elapsed >= Mathf.Max(0.01f, chargeSeconds)) Enter(LaserFirePhase.Firing);
                break;
            case LaserFirePhase.Firing:
                if (!held)
                {
                    Enter(LaserFirePhase.Cooldown);
                    break;
                }
                float damageTime = Mathf.Min(dt, Mathf.Max(0f, maxDuration - previousElapsed));
                if (Elapsed >= maxDuration)
                {
                    _requiresRelease = true;
                    Enter(LaserFirePhase.Cooldown);
                }
                return damageTime;
            case LaserFirePhase.Cooldown:
                if (!held) _requiresRelease = false;
                if (Elapsed >= FadeSeconds) Enter(LaserFirePhase.Idle);
                break;
        }
        return 0f;
    }

    public void Reset()
    {
        Enter(LaserFirePhase.Idle);
        _requiresRelease = false;
    }

    private void Enter(LaserFirePhase phase)
    {
        Phase = phase;
        Elapsed = 0f;
    }
}

public readonly record struct LaserBeamSample(
    int ActorId, LaserFirePhase Phase, float Elapsed, Vector3 Origin, Vector3 Endpoint, Vector3 Normal);

internal readonly record struct LaserRayHit(Vector3 Endpoint, Vector3 Normal, GodotObject? Collider)
{
    public static LaserRayHit Trace(RayCast3D ray, float range, bool hasOcean)
    {
        const float waterHeight = 0.2f;
        Vector3 origin = ray.GlobalPosition;
        Vector3 forward = -ray.GlobalBasis.Z.Normalized();
        bool hitsWater = hasOcean && forward.Y < 0f && origin.Y + forward.Y * range < waterHeight;
        if (hitsWater)
            range = Mathf.Clamp((origin.Y - waterHeight) / -forward.Y, 0.01f, range);

        ray.TargetPosition = new Vector3(0f, 0f, -range);
        ray.ForceRaycastUpdate();
        if (!ray.IsColliding())
            return new LaserRayHit(origin + forward * range, hitsWater ? Vector3.Up : Vector3.Zero, null);

        Vector3 normal = ray.GetCollisionNormal();
        return new LaserRayHit(ray.GetCollisionPoint(), normal.LengthSquared() > 0.01f ? normal : -forward, ray.GetCollider());
    }
}
