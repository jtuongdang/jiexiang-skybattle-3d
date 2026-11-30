using Godot;

namespace SkyBattle3D.Flight;

public readonly record struct FlightInputSample(
    float ThrottleAxis,
    float PitchInput,
    float YawInput,
    float ManualRollInput,
    bool BoostHeld);

public sealed class FlightState
{
    public RunwayDeparture? Departure { get; set; }
    public float Throttle { get; set; } = 0.62f;
    public float CurrentSpeed { get; set; } = 115.0f;
    public float BoostEnergy { get; set; } = 100.0f;
    public bool IsBoosting { get; set; }
    public bool IsHyperDashActive { get; set; }
    public float BoostRegenCooldown { get; set; }
    public float SmoothedPitchRateRad { get; set; }
    public float SmoothedYawRateRad { get; set; }
    public float SmoothedRollRateRad { get; set; }
    public Vector3 Velocity { get; set; } = Vector3.Forward * 115.0f;
    public float AltitudeMeters { get; set; }

    public void Reset(FlightConfig config, Basis spawnBasis, float spawnY)
    {
        Departure = null;
        Throttle = Mathf.Clamp(config.InitialThrottle, 0.0f, 1.0f);
        CurrentSpeed = Mathf.Lerp(config.MinSpeed, config.MaxThrottleSpeed, Throttle);
        BoostEnergy = config.MaxBoostEnergy;
        IsBoosting = false;
        IsHyperDashActive = false;
        BoostRegenCooldown = 0.0f;
        SmoothedPitchRateRad = 0.0f;
        SmoothedYawRateRad = 0.0f;
        SmoothedRollRateRad = 0.0f;
        if (config.AircraftId == CarrierDefinition.Code)
        {
            Throttle = 0;
            CurrentSpeed = 0;
        }
        Vector3 forward = (-spawnBasis.Z).Normalized();
        Velocity = forward * CurrentSpeed;
        AltitudeMeters = spawnY - config.SeaLevelY;
    }
}

/// <summary>
/// Pure fixed-step arcade flight simulation decoupled from Godot scene nodes, camera, and visuals.
/// </summary>
public static class FlightSimulation
{
    internal static void UpdateBoostEnergy(FlightConfig config, FlightState state, bool boostHeld, float dt)
    {
        bool canBoost = state.IsBoosting
            ? state.BoostEnergy > 0.5f
            : state.BoostEnergy >= config.MinBoostEnergyToActivate;

        state.IsBoosting = boostHeld && canBoost;

        if (state.IsBoosting)
        {
            state.BoostEnergy = Mathf.Max(0.0f, state.BoostEnergy - config.BoostDrainPerSecond * dt);
            state.BoostRegenCooldown = config.BoostRegenDelaySeconds;
            if (state.BoostEnergy <= 0.05f)
            {
                state.IsBoosting = false;
            }
        }
        else
        {
            if (state.BoostRegenCooldown > 0.0f)
            {
                state.BoostRegenCooldown = Mathf.Max(0.0f, state.BoostRegenCooldown - dt);
            }
            else
            {
                state.BoostEnergy = Mathf.Min(
                    config.MaxBoostEnergy,
                    state.BoostEnergy + config.BoostRegenPerSecond * dt);
            }
        }
    }

    public static Basis Step(
        Basis currentBasis,
        float currentY,
        in FlightInputSample input,
        FlightConfig config,
        FlightState state,
        float dt)
    {
        if (dt <= 0.0f)
        {
            return currentBasis;
        }

        if (config.AircraftId == CarrierDefinition.Code)
            return CarrierDefinition.Step(currentBasis, currentY, input, config, state, dt);

        // 1. Update throttle (0..1)
        state.Throttle = Mathf.Clamp(
            state.Throttle + input.ThrottleAxis * config.ThrottleChangeRate * dt,
            0.0f,
            1.0f);

        // 2. Update boost state and energy pool
        UpdateBoostEnergy(config, state, input.BoostHeld, dt);

        // 3. Compute target airspeed and accelerate/decelerate smoothly (supports Viper R HyperDash burst)
        float targetSpeed = state.IsHyperDashActive
            ? config.BoostMaxSpeed * 1.38f
            : (state.IsBoosting
                ? config.BoostMaxSpeed
                : Mathf.Lerp(config.MinSpeed, config.MaxThrottleSpeed, state.Throttle));

        float accelRate = state.IsHyperDashActive
            ? Mathf.Max(config.BoostAcceleration * 2.1f, 210.0f)
            : (state.IsBoosting
                ? config.BoostAcceleration
                : (targetSpeed >= state.CurrentSpeed ? config.Acceleration : config.Deceleration));

        state.CurrentSpeed = Mathf.MoveToward(state.CurrentSpeed, targetSpeed, accelRate * dt);

        Basis basis = StepOrientation(currentBasis, input, config, state, dt);
        Vector3 forward = (-basis.Z).Normalized();
        Vector3 requestedVelocity = forward * state.CurrentSpeed;
        state.Velocity = config.VelocityResponse > 0f
            ? state.Velocity.Lerp(requestedVelocity, 1f - Mathf.Exp(-config.VelocityResponse * dt))
            : requestedVelocity;
        state.AltitudeMeters = currentY - config.SeaLevelY;
        return basis;
    }

    internal static Basis StepOrientation(Basis currentBasis, in FlightInputSample input,
        FlightConfig config, FlightState state, float dt)
    {
        // Rotational rates (Right-handed Godot: +X Right, +Y Up, -Z Forward)
        Basis basis = currentBasis.Orthonormalized();
        Vector3 forward = (-basis.Z).Normalized();

        float targetPitchRad = Mathf.DegToRad(config.PitchSpeedDeg) * Mathf.Clamp(input.PitchInput, -1.0f, 1.0f);
        float targetYawRad = Mathf.DegToRad(config.YawSpeedDeg) * Mathf.Clamp(input.YawInput, -1.0f, 1.0f);

        // Roll: manual A/D takes priority; otherwise blend gentle auto-bank into mouse yaw + horizon auto-level
        float manualRoll = Mathf.Clamp(input.ManualRollInput, -1.0f, 1.0f);
        float targetRollRad;
        if (Mathf.Abs(manualRoll) > 0.02f)
        {
            targetRollRad = Mathf.DegToRad(config.RollSpeedDeg) * manualRoll;
        }
        else
        {
            targetRollRad = ComputeAssistedRollRate(
                basis,
                forward,
                Mathf.Clamp(input.YawInput, -1.0f, 1.0f),
                config);
        }

        float angBlend = 1.0f - Mathf.Exp(-config.AngularResponsiveness * dt);
        float rollBlend = 1.0f - Mathf.Exp(-config.RollResponsiveness * dt);

        state.SmoothedPitchRateRad = Mathf.Lerp(state.SmoothedPitchRateRad, targetPitchRad, angBlend);
        state.SmoothedYawRateRad = Mathf.Lerp(state.SmoothedYawRateRad, targetYawRad, angBlend);
        state.SmoothedRollRateRad = Mathf.Lerp(state.SmoothedRollRateRad, targetRollRad, rollBlend);

        // Apply local pitch (+X rotates nose -Z toward +Y)
        basis = basis.Rotated(basis.X.Normalized(), state.SmoothedPitchRateRad * dt);
        forward = (-basis.Z).Normalized();

        // Apply local yaw (-angle around +Y turns nose -Z toward +X Right)
        basis = basis.Rotated(basis.Y.Normalized(), -state.SmoothedYawRateRad * dt);
        forward = (-basis.Z).Normalized();

        // Apply arcade coordinated turn around world Up when banked
        float bankRightFactor = Mathf.Clamp(-basis.X.Y, -1.0f, 1.0f);
        float coordinatedWorldYaw = bankRightFactor * Mathf.DegToRad(config.YawSpeedDeg) * config.BankToTurnFactor;
        if (Mathf.Abs(coordinatedWorldYaw) > 0.0001f)
        {
            basis = basis.Rotated(Vector3.Up, -coordinatedWorldYaw * dt);
            forward = (-basis.Z).Normalized();
        }

        // Apply roll (+angle around forward -Z dips right wing -Y)
        basis = basis.Rotated(forward, state.SmoothedRollRateRad * dt).Orthonormalized();
        return basis;
    }

    private static float ComputeAssistedRollRate(
        Basis basis,
        Vector3 forward,
        float yawInput,
        FlightConfig config)
    {
        Vector3 projectedWorldUp = Vector3.Up - forward * Vector3.Up.Dot(forward);
        if (projectedWorldUp.LengthSquared() < 0.02f)
        {
            return 0.0f;
        }

        Vector3 horizonUp = projectedWorldUp.Normalized();
        float desiredBankRad = Mathf.DegToRad(config.MouseTurnBankAngleDeg) * yawInput;
        Vector3 desiredUp = horizonUp.Rotated(forward, desiredBankRad).Normalized();

        float sinErr = basis.Y.Cross(desiredUp).Dot(forward);
        float cosErr = Mathf.Clamp(basis.Y.Dot(desiredUp), -1.0f, 1.0f);
        float rollErrorRad = Mathf.Atan2(sinErr, cosErr);

        float maxAssistRate = Mathf.DegToRad(config.RollSpeedDeg * 0.75f);
        return Mathf.Clamp(rollErrorRad * config.AutoLevelStrength, -maxAssistRate, maxAssistRate);
    }
}
