using Godot;

namespace SkyBattle3D.Flight;

internal enum HoverPhase
{
    Off,
    Braking,
    Holding,
    Accelerating
}

public partial class PlayerAircraft
{
    private const float HoverDeceleration = 48f;
    private const float HoverAccelerationChangeRate = 36f;
    private const float HoverLateralDeceleration = 24f;
    private const float HoverYawRate = 62f;
    private const float HoverBrakePitchDegrees = 7f;
    private const float HoverSpeedTolerance = 0.05f;
    private float _hoverAcceleration;
    private float _hoverThrottleCommand;

    [Export] public bool AllowFreeFlightHover { get; set; }

    internal bool CanHover => AllowFreeFlightHover && SelectedClassId == AircraftClassId.FalconX &&
        !TouchInput.Enabled && !OnlineNetworkControlled;
    internal HoverPhase Hover { get; private set; }
    internal bool IsHovering => Hover is HoverPhase.Braking or HoverPhase.Holding;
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
                if (Hover != HoverPhase.Accelerating)
                    _hoverThrottleCommand = Mathf.Max(0.30f, State.Throttle);
                Hover = HoverPhase.Braking;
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

    private void CancelHover()
    {
        Hover = HoverPhase.Off;
        HoverLookRadians = Vector2.Zero;
        _hoverAcceleration = 0f;
        _hoverThrottleCommand = 0f;
    }

    private void BeginHoverAcceleration()
    {
        Hover = HoverPhase.Accelerating;
        HoverLookRadians = Vector2.Zero;
    }

    private float ApproachHoverSpeed(float speed, float targetSpeed, float accelerationLimit, float dt)
    {
        float difference = targetSpeed - speed;
        // Leave enough speed to taper acceleration to zero at the target.
        float goal = Mathf.Sign(difference) * Mathf.Min(accelerationLimit,
            Mathf.Sqrt(2f * HoverAccelerationChangeRate * Mathf.Abs(difference)));
        _hoverAcceleration = Mathf.MoveToward(_hoverAcceleration, goal, HoverAccelerationChangeRate * dt);
        float next = speed + _hoverAcceleration * dt;
        if (difference > 0f) return Mathf.Min(next, targetSpeed);
        if (difference < 0f) return Mathf.Max(next, targetSpeed);
        return targetSpeed;
    }

    private void StepHover(in FlightInputSample input, FlightConfig config, float dt)
    {
        FlightSimulation.UpdateBoostEnergy(config, State, boostHeld: false, dt);
        State.Throttle = Mathf.MoveToward(State.Throttle, 0f, dt * config.ThrottleChangeRate);
        float speed = Velocity.Length();
        if (Hover == HoverPhase.Braking && speed > HoverSpeedTolerance)
        {
            State.CurrentSpeed = Mathf.Max(0f, ApproachHoverSpeed(speed, 0f, HoverDeceleration, dt));
            State.Velocity = Velocity * (State.CurrentSpeed / speed);
        }
        else
        {
            _hoverAcceleration = 0f;
            Hover = HoverPhase.Holding;
            State.CurrentSpeed = 0f;
            State.Velocity = Vector3.Zero;
        }

        Basis body = GlobalBasis.Orthonormalized();
        Vector3 forward = -body.Z;
        Vector3 heading = new(forward.X, 0f, forward.Z);
        if (heading.LengthSquared() < 0.0001f)
            heading = Vector3.Up.Cross(body.X);

        Basis level = Basis.LookingAt(heading);
        float brakingPitch = Mathf.DegToRad(HoverBrakePitchDegrees) *
            Mathf.Clamp(-_hoverAcceleration / HoverDeceleration, 0f, 1f);
        Basis brakingAttitude = level.Rotated(level.X, brakingPitch);
        float settle = 1f - Mathf.Exp(-8f * dt);
        Basis aligned = new(body.GetRotationQuaternion().Slerp(brakingAttitude.GetRotationQuaternion(), settle));
        float yaw = -Mathf.DegToRad(HoverYawRate) * input.ManualRollInput;
        GlobalBasis = aligned.Rotated(Vector3.Up, yaw * dt).Orthonormalized();
        State.SmoothedPitchRateRad = Mathf.Lerp(State.SmoothedPitchRateRad, 0f, settle);
        State.SmoothedYawRateRad = 0f;
        State.SmoothedRollRateRad = Mathf.Lerp(State.SmoothedRollRateRad, 0f, settle);
    }

    private void StepHoverAcceleration(in FlightInputSample input, FlightConfig config, float dt)
    {
        _hoverThrottleCommand = Mathf.Clamp(_hoverThrottleCommand + input.ThrottleAxis * config.ThrottleChangeRate * dt, 0f, 1f);
        State.Throttle = Mathf.MoveToward(State.Throttle, _hoverThrottleCommand, config.ThrottleChangeRate * 0.7f * dt);
        FlightSimulation.UpdateBoostEnergy(config, State, input.BoostHeld, dt);
        GlobalBasis = FlightSimulation.StepOrientation(GlobalBasis, input, config, State, dt);
        Vector3 forward = -GlobalBasis.Z;
        float along = Velocity.Dot(forward);
        Vector3 lateral = Velocity - forward * along;
        // A turn during braking can leave velocity pointed away from the nose.
        // Keep that momentum at launch and damp it as the engines spool up.
        lateral = lateral.MoveToward(Vector3.Zero, HoverLateralDeceleration * dt);
        float target = State.IsBoosting ? config.BoostMaxSpeed : Mathf.Lerp(config.MinSpeed, config.MaxThrottleSpeed, State.Throttle);
        float limit = target < along ? config.Deceleration : State.IsBoosting ? config.BoostAcceleration : config.Acceleration;
        float nextAlong = ApproachHoverSpeed(along, target, limit, dt);
        if (along >= 0f) nextAlong = Mathf.Max(0f, nextAlong);
        State.Velocity = forward * nextAlong + lateral;
        State.CurrentSpeed = State.Velocity.Length();

        if (Mathf.Abs(nextAlong - target) < 0.25f && lateral.LengthSquared() < 0.25f
            && Mathf.Abs(State.Throttle - _hoverThrottleCommand) < 0.01f && Mathf.Abs(_hoverAcceleration) < 3f)
            CancelHover();
    }
}
