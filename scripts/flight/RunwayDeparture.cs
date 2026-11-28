using Godot;
using SkyBattle3D.Combat;
using SkyBattle3D.World;

namespace SkyBattle3D.Flight;

/// <summary>Short shared takeoff path at the beginning of a pilot's first sortie.</summary>
public readonly record struct RunwayDeparture(byte Airfield, byte Lane, float ElapsedSeconds)
{
    public const float Duration = 4.8f;
    public const float RollDuration = 2.65f;
    public string AirfieldName => LaunchAirfields.Sites[Airfield].Name;
    public bool IsRolling => ElapsedSeconds < RollDuration;

    internal bool IsValid => Airfield < LaunchAirfields.AirfieldCount && Lane < LaunchAirfields.LanesPerAirfield
        && float.IsFinite(ElapsedSeconds) && ElapsedSeconds >= 0 && ElapsedSeconds <= Duration;

    internal Transform3D Sample(out Vector3 velocity)
    {
        LaunchAirfields.Site site = LaunchAirfields.Sites[Airfield];
        const float acceleration = 27;
        float distance = 0.5f * acceleration * ElapsedSeconds * ElapsedSeconds;
        float forwardSpeed = acceleration * ElapsedSeconds;
        float climb = Mathf.Clamp((ElapsedSeconds - RollDuration) / (Duration - RollDuration), 0, 1);
        float height = 104 * climb * climb * (3 - 2 * climb);
        float climbSpeed = 104 * 6 * climb * (1 - climb) / (Duration - RollDuration);
        Vector3 forward = -site.Basis.Z;
        velocity = forward * forwardSpeed + Vector3.Up * climbSpeed;
        Vector3 position = site.Center + site.Basis.X * LaunchAirfields.LaneOffset(Lane)
            + site.Basis.Z * (LaunchAirfields.DeckLength * 0.5f - 30 - distance)
            + Vector3.Up * (LaunchAirfields.DeckCenterY + 2.4f + height);
        // Delay the full rotation until the rear of the longest airframe has cleared the deck.
        float slope = Mathf.Min(climbSpeed / Mathf.Max(1, forwardSpeed), height / 15);
        Basis attitude = Basis.LookingAt(forward + Vector3.Up * slope, Vector3.Up);
        return new Transform3D(attitude, position);
    }

    internal void Begin(CharacterBody3D aircraft, FlightState flight, FlightConfig config, CombatantState combat)
    {
        Transform3D pose = Sample(out Vector3 velocity);
        aircraft.GlobalTransform = pose;
        flight.Reset(config, pose.Basis, pose.Origin.Y);
        flight.Departure = this;
        ApplySample(flight, config, velocity, pose.Origin.Y, ElapsedSeconds);
        aircraft.Velocity = velocity;
        combat.InvulnerableTimer = Mathf.Max(combat.InvulnerableTimer, Duration + 0.25f);
    }

    internal void Step(CharacterBody3D aircraft, FlightState flight, FlightConfig config, float dt, bool holdAtEnd = false)
    {
        RunwayDeparture next = this with { ElapsedSeconds = Mathf.Min(ElapsedSeconds + dt, Duration) };
        Transform3D pose = next.Sample(out Vector3 velocity);
        aircraft.GlobalBasis = pose.Basis;
        aircraft.Velocity = (pose.Origin - aircraft.GlobalPosition) / dt;
        aircraft.MoveAndSlide();
        ApplySample(flight, config, velocity, aircraft.GlobalPosition.Y, next.ElapsedSeconds);
        flight.Departure = holdAtEnd || next.ElapsedSeconds < Duration ? next : null;
    }

    private static void ApplySample(FlightState flight, FlightConfig config, Vector3 velocity, float altitude, float elapsed)
    {
        float speed = velocity.Length();
        flight.CurrentSpeed = speed;
        float cruisePower = Mathf.Clamp((speed - config.MinSpeed) / Mathf.Max(1, config.MaxThrottleSpeed - config.MinSpeed), 0, 1);
        float takeoffPower = Mathf.Lerp(0.38f, 0.92f, Mathf.SmoothStep(0, 1.2f, elapsed));
        flight.Throttle = Mathf.Lerp(takeoffPower, cruisePower, Mathf.SmoothStep(RollDuration, Duration, elapsed));
        flight.Velocity = velocity;
        flight.AltitudeMeters = altitude - config.SeaLevelY;
    }
}
