using Godot;

namespace SkyBattle3D.Flight;

internal enum HoverPhase
{
    Off,
    Braking,
    Holding,
    Accelerating
}

internal struct HoverMotionState
{
    private const float HoverDeceleration = 48f;
    private const float HoverAccelerationChangeRate = 36f;
    private const float HoverLateralDeceleration = 24f;
    private const float HoverYawRate = 62f;
    private const float HoverBrakePitchDegrees = 7f;
    private const float HoverSpeedTolerance = 0.05f;

    public HoverPhase Phase;
    public float Acceleration;
    public float ThrottleCommand;

    public readonly bool IsHovering => Phase is HoverPhase.Braking or HoverPhase.Holding;
    public readonly bool IsActive => Phase != HoverPhase.Off;

    public void BeginBraking(float currentThrottle)
    {
        if (Phase != HoverPhase.Accelerating)
            ThrottleCommand = Mathf.Max(0.30f, currentThrottle);
        Phase = HoverPhase.Braking;
    }

    public void BeginAcceleration()
    {
        Phase = HoverPhase.Accelerating;
    }

    public void Cancel()
    {
        Phase = HoverPhase.Off;
        Acceleration = 0f;
        ThrottleCommand = 0f;
    }

    private float ApproachSpeed(float speed, float targetSpeed, float accelerationLimit, float dt)
    {
        float difference = targetSpeed - speed;
        float goal = Mathf.Sign(difference) * Mathf.Min(accelerationLimit,
            Mathf.Sqrt(2f * HoverAccelerationChangeRate * Mathf.Abs(difference)));
        Acceleration = Mathf.MoveToward(Acceleration, goal, HoverAccelerationChangeRate * dt);
        float next = speed + Acceleration * dt;
        if (difference > 0f) return Mathf.Min(next, targetSpeed);
        if (difference < 0f) return Mathf.Max(next, targetSpeed);
        return targetSpeed;
    }

    public Basis Step(Basis currentBasis, Vector3 currentVelocity, in FlightInputSample input, FlightConfig config, FlightState state, float dt)
    {
        if (IsHovering)
        {
            FlightSimulation.UpdateBoostEnergy(config, state, boostHeld: false, dt);
            state.Throttle = Mathf.MoveToward(state.Throttle, 0f, dt * config.ThrottleChangeRate);
            float speed = currentVelocity.Length();
            if (Phase == HoverPhase.Braking && speed > HoverSpeedTolerance)
            {
                state.CurrentSpeed = Mathf.Max(0f, ApproachSpeed(speed, 0f, HoverDeceleration, dt));
                state.Velocity = currentVelocity * (state.CurrentSpeed / speed);
            }
            else
            {
                Acceleration = 0f;
                Phase = HoverPhase.Holding;
                state.CurrentSpeed = 0f;
                state.Velocity = Vector3.Zero;
            }

            Basis body = currentBasis.Orthonormalized();
            Vector3 forward = -body.Z;
            Vector3 heading = new(forward.X, 0f, forward.Z);
            if (heading.LengthSquared() < 0.0001f)
                heading = Vector3.Up.Cross(body.X);

            Basis level = Basis.LookingAt(heading);
            float brakingPitch = Mathf.DegToRad(HoverBrakePitchDegrees) *
                Mathf.Clamp(-Acceleration / HoverDeceleration, 0f, 1f);
            Basis brakingAttitude = level.Rotated(level.X, brakingPitch);
            float settle = 1f - Mathf.Exp(-8f * dt);
            Basis aligned = new(body.GetRotationQuaternion().Slerp(brakingAttitude.GetRotationQuaternion(), settle));
            float yaw = -Mathf.DegToRad(HoverYawRate) * input.ManualRollInput;
            state.SmoothedPitchRateRad = Mathf.Lerp(state.SmoothedPitchRateRad, 0f, settle);
            state.SmoothedYawRateRad = 0f;
            state.SmoothedRollRateRad = Mathf.Lerp(state.SmoothedRollRateRad, 0f, settle);
            return aligned.Rotated(Vector3.Up, yaw * dt).Orthonormalized();
        }

        // HoverPhase.Accelerating
        ThrottleCommand = Mathf.Clamp(ThrottleCommand + input.ThrottleAxis * config.ThrottleChangeRate * dt, 0f, 1f);
        state.Throttle = Mathf.MoveToward(state.Throttle, ThrottleCommand, config.ThrottleChangeRate * 0.7f * dt);
        FlightSimulation.UpdateBoostEnergy(config, state, input.BoostHeld, dt);
        Basis oriented = FlightSimulation.StepOrientation(currentBasis, input, config, state, dt);
        Vector3 fwd = -oriented.Z;
        float along = currentVelocity.Dot(fwd);
        Vector3 lateral = currentVelocity - fwd * along;
        lateral = lateral.MoveToward(Vector3.Zero, HoverLateralDeceleration * dt);
        float target = state.IsBoosting ? config.BoostMaxSpeed : Mathf.Lerp(config.MinSpeed, config.MaxThrottleSpeed, state.Throttle);
        float limit = target < along ? config.Deceleration : state.IsBoosting ? config.BoostAcceleration : config.Acceleration;
        float nextAlong = ApproachSpeed(along, target, limit, dt);
        if (along >= 0f) nextAlong = Mathf.Max(0f, nextAlong);
        state.Velocity = fwd * nextAlong + lateral;
        state.CurrentSpeed = state.Velocity.Length();

        if (Mathf.Abs(nextAlong - target) < 0.25f && lateral.LengthSquared() < 0.25f
            && Mathf.Abs(state.Throttle - ThrottleCommand) < 0.01f && Mathf.Abs(Acceleration) < 3f)
            Cancel();

        return oriented;
    }
}

public partial class PlayerAircraft
{
    private HoverMotionState _hoverState;

    [Export] public bool AllowFreeFlightHover { get; set; } = true;

    internal bool CanHover => !TouchInput.Enabled && SelectedClassId != AircraftClassId.Colossus;
    internal HoverPhase Hover => _hoverState.Phase;
    internal bool IsHovering => _hoverState.IsHovering;
    internal Vector2 HoverLookRadians { get; private set; }

    private bool HandleHoverInput(InputEvent input)
    {
        if (!CanHover || !CombatState.IsAlive || !_hasWindowFocus) return false;

        if (input.IsActionPressed("flight_hover"))
        {
            if (IsHovering)
                BeginHoverAcceleration();
            else
            {
                _hoverState.BeginBraking(State.Throttle);
                _mouseAimOffset = Vector2.Zero;
                _mouseIdleTimer = 0f;
            }
            return true;
        }

        if (IsHovering && input.IsActionPressed("throttle_up"))
        {
            BeginHoverAcceleration();
            return true;
        }

        return false;
    }

    private void AddHoverLook(Vector2 movement)
    {
        float sensitivity = 0.0035f * MouseSensitivityMultiplier * (Config?.MouseSensitivity ?? 1f);
        Vector2 next = HoverLookRadians + movement * sensitivity;
        HoverLookRadians = new Vector2(
            Mathf.Clamp(next.X, Mathf.DegToRad(-155f), Mathf.DegToRad(155f)),
            Mathf.Clamp(next.Y, Mathf.DegToRad(-50f), Mathf.DegToRad(55f)));
    }

    internal void CancelHover()
    {
        _hoverState.Cancel();
        HoverLookRadians = Vector2.Zero;
    }

    private void BeginHoverAcceleration()
    {
        _hoverState.BeginAcceleration();
        HoverLookRadians = Vector2.Zero;
    }

    internal void StepOnlineHoverPrediction(in FlightInputSample input, FlightConfig config, float dt)
    {
        GlobalBasis = _hoverState.Step(GlobalBasis, Velocity, input, config, State, dt);
    }

    private void StepHover(in FlightInputSample input, FlightConfig config, float dt)
    {
        GlobalBasis = _hoverState.Step(GlobalBasis, Velocity, input, config, State, dt);
    }

    private void StepHoverAcceleration(in FlightInputSample input, FlightConfig config, float dt)
    {
        GlobalBasis = _hoverState.Step(GlobalBasis, Velocity, input, config, State, dt);
    }
}
