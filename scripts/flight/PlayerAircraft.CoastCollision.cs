using Godot;

namespace SkyBattle3D.Flight;

public partial class PlayerAircraft
{
    [Export] public bool UseCoastCollision { get; set; }

    private float _coastScrapeCooldown;
    private bool UsesCoastCollision => UseCoastCollision && SelectedClassId == AircraftClassId.FalconX
        && !OnlineNetworkControlled;
    internal bool CanApplyCoastScrape => _coastScrapeCooldown <= 0f;

    private void ConfigureCoastCollision()
    {
        if (!UseCoastCollision) return;

        bool active = UsesCoastCollision;
        foreach (Node child in GetChildren())
            if (child is CollisionShape3D shape && shape.Name.ToString().StartsWith("Coast", System.StringComparison.Ordinal))
                shape.Disabled = !active;

        if (active)
        {
            GetNode<CollisionShape3D>("FuselageCollision").Disabled = true;
            GetNode<CollisionShape3D>("WingsCollision").Disabled = true;
        }
        _coastScrapeCooldown = 0f;
    }

    internal void RegisterCoastScrape(string part, float damage)
    {
        _coastScrapeCooldown = 0.28f;
        ShowStatusMessage($"COLLISION {part} · −{Mathf.CeilToInt(damage)} HP");
    }

    private bool ResolveCoastFlightCollision(Vector3 incoming, Basis previousOrientation, float dt, bool hitWater)
    {
        if (_combatSim == null) return false;
        if (hitWater) return _combatSim.ResolveFlightCollision(this, hitWater: true);
        if (GetSlideCollisionCount() == 0) return false;

        Basis previous = previousOrientation.Orthonormalized();
        Quaternion rotation = (previous.Transposed() * GlobalBasis.Orthonormalized()).GetRotationQuaternion();
        if (rotation.W < 0f) rotation = -rotation;
        float angle = rotation.GetAngle();
        Vector3 angularVelocity = angle > 0.0001f
            ? (previous * rotation.GetAxis()) * (angle / dt)
            : Vector3.Zero;

        bool destroyed = _combatSim.ResolveCoastContact(this, incoming, angularVelocity);
        if (!destroyed)
        {
            // The solver has removed the velocity pressing into the surface.
            State.Velocity = Velocity;
            State.CurrentSpeed = Mathf.Min(State.CurrentSpeed, Velocity.Length());
        }
        return destroyed;
    }
}
