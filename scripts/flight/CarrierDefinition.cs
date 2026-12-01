using Godot;

namespace SkyBattle3D.Flight;

/// <summary>Carrier dimensions are deliberately reduced to fit Archipelago flight units.</summary>
public static class CarrierDefinition
{
    public const string Code = "cvn01_colossus";
    internal const string ModelPath = "res://assets/ships/colossus/CVN01_Gameplay.glb";
    internal const string DeckFighterPath = "res://assets/ships/colossus/CVN01_DeckFighter.glb";
    internal const int BayCount = 3;
    internal const float DeckFighterScale = 0.35f;
    public const float Scale = 0.6f;
    public const float HoverMin = 65f;
    public const float HoverMax = 600f;

    public static AircraftClassSpec CreateSpec(AircraftClassSpec baseline) => baseline with
    {
        ClassId = AircraftClassId.Colossus, CodeId = Code, DisplayName = "CVN-01 Colossus",
        RoleSubtitle = "CHỈ HUY CHIẾN HẠM · 4v4", AccentColor = new Color("69DFFF"),
        UsesTemporaryProceduralModel = false, AssetReplacementNote = "",
        ImportedModelPath = ModelPath,
        HangarModelPath = ModelPath,
        ImportedModelScale = Scale, MinSpeed = 0, MaxThrottleSpeed = 80, BoostMaxSpeed = 110,
        Acceleration = 10, Deceleration = 10, BoostAcceleration = 12,
        PitchSpeedDeg = 20, YawSpeedDeg = 6, RollSpeedDeg = 45,
        AngularResponsiveness = 2, RollResponsiveness = 2,
        MaxHealth = 40000, MaxShield = 12000, MaxMissileCharges = 4,
        GunDamage = 100, GunFireInterval = .12f,
        TrainingLaser = new(new Vector3(0, 43, -345), new Color("65E9FF"), .25f, 5f, 180f, 1600f)
    };

    internal static Transform3D StarboardBayPose(int lane) => new(
        new Basis(Vector3.Up, -Mathf.Pi / 2),
        new Vector3(113.5f, -38f, lane switch { 0 => -315f, 1 => -35f, _ => 275f }) * Scale);

    internal static void AddCollision(CharacterBody3D body, bool allowFlightCollision = true)
    {
        body.CollisionMask = allowFlightCollision ? 9u : 0u;
        body.AddChild(new CollisionShape3D
        {
            Name = "CarrierHull", Position = new Vector3(0, 10, 0),
            Shape = new BoxShape3D { Size = new Vector3(146, 60, 634) }
        });
        body.AddChild(new CollisionShape3D
        {
            Name = "CarrierBridge", Position = new Vector3(67, 67, 100),
            Shape = new BoxShape3D { Size = new Vector3(60, 100, 117) }
        });
    }

    internal static Basis Step(Basis basis, float altitude, FlightInputSample input, FlightConfig config, FlightState state, float dt)
    {
        // W/S adjusts signed propulsion. Mouse yaw steers and mouse pitch changes hover height.
        state.Throttle = Mathf.Clamp(state.Throttle + input.ThrottleAxis * dt * .35f, -.45f, 1f);
        float speed = state.Throttle * config.MaxThrottleSpeed;
        state.CurrentSpeed = Mathf.MoveToward(state.CurrentSpeed, speed, config.Acceleration * dt);
        Vector3 forward = -basis.Z;
        forward.Y = 0;
        basis = Basis.LookingAt(forward.Normalized(), Vector3.Up)
            .Rotated(Vector3.Up, -input.YawInput * Mathf.DegToRad(config.YawSpeedDeg) * dt);
        float vertical = input.PitchInput * 30f;
        if (altitude < HoverMin) vertical = Mathf.Max(vertical, (HoverMin - altitude) * 2);
        if (altitude > HoverMax) vertical = Mathf.Min(vertical, (HoverMax - altitude) * 2);
        Vector3 desired = -basis.Z * state.CurrentSpeed + Vector3.Up * vertical;
        state.Velocity = state.Velocity.Lerp(desired, 1 - Mathf.Exp(-2f * dt));
        state.IsBoosting = false;
        state.AltitudeMeters = altitude;
        return basis;
    }
}
