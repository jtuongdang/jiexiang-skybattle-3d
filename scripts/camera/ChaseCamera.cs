using Godot;
using SkyBattle3D.Combat;
using SkyBattle3D.Flight;
using SkyBattle3D.Network;
using SkyBattle3D.Settings;

namespace SkyBattle3D.Camera;

/// <summary>
/// Smooth third-person chase camera rig decoupled from the aircraft physics body.
/// Anchors distance directly to the aircraft while smoothing rotational follow, keeps the horizon readable,
/// widens FOV during Boost, and supports configurable combat trauma shake (with live Settings slider).
/// </summary>
public partial class ChaseCamera : Node3D
{
    [ExportGroup("Target")]
    [Export] public NodePath TargetPath { get; set; } = new("../FalconX");

    [ExportGroup("Framing (Bottom-Left Reference)")]
    [Export(PropertyHint.Range, "5.0,25.0,0.25")] public float FollowDistance { get; set; } = 11.2f;
    [Export(PropertyHint.Range, "0.5,10.0,0.2")] public float FollowHeight { get; set; } = 2.85f;
    [Export(PropertyHint.Range, "10.0,80.0,1.0")] public float LookAheadDistance { get; set; } = 30.0f;
    [Export(PropertyHint.Range, "0.0,8.0,0.2")] public float LookAboveNoseOffset { get; set; } = 1.65f;

    [ExportGroup("Smoothing & Horizon")]
    [Export(PropertyHint.Range, "2.0,25.0,0.5")] public float RotationSharpness { get; set; } = 9.5f;
    [Export(PropertyHint.Range, "2.0,25.0,0.5")] public float OffsetSharpness { get; set; } = 12.0f;
    [Export(PropertyHint.Range, "0.0,1.0,0.05")] public float HorizonLockWeight { get; set; } = 0.70f;

    [ExportGroup("Dynamic FOV, Shake & Comfort")]
    [Export(PropertyHint.Range, "45.0,90.0,1.0")] public float BaseFov { get; set; } = 62.0f;
    [Export(PropertyHint.Range, "0.0,22.0,0.5")] public float BoostFovIncrease { get; set; } = 9.5f;
    [Export(PropertyHint.Range, "0.0,4.0,0.1")] public float BoostDistancePullback { get; set; } = 1.35f;
    [Export(PropertyHint.Range, "2.0,16.0,0.5")] public float FovSharpness { get; set; } = 6.5f;
    [Export] public bool ReduceCameraEffects { get; set; } = false;
    [Export(PropertyHint.Range, "0.0,1.0,0.05")] public float CameraEffectsScale { get; set; } = 1.0f;
    [Export(PropertyHint.Range, "0.0,1.0,0.05")] public float CameraShakeScale { get; set; } = 0.75f;

    private PlayerAircraft? _target;
    private RemoteAircraftProxy? _spectatorTarget;
    private float _spectatorCameraClearance = 1f;
    private Camera3D? _camera;
    private Basis _smoothedFollowBasis = Basis.Identity;
    private float _hoverViewBlend;
    private float _currentDynamicPullback;
    private float _shakeTrauma;
    private float _shakeClock;

    public float CurrentFov => _camera?.Fov ?? BaseFov;
    public Camera3D? ActiveCamera => _camera;

    public override void _Ready()
    {
        _camera = GetNodeOrNull<Camera3D>("Camera3D");
        if (_camera != null)
        {
            _camera.Fov = BaseFov;
            _camera.Current = true;
        }

        UserSettings.EnsureLoaded();
        ApplySharedUserSettings();
        UserSettings.Changed += ApplySharedUserSettings;

        BindTarget();
        SnapToTarget();
    }

    public override void _ExitTree()
    {
        UserSettings.Changed -= ApplySharedUserSettings;
    }

    private void ApplySharedUserSettings()
    {
        ReduceCameraEffects = UserSettings.ReduceCameraEffects;
        SetCameraShakeScale(UserSettings.CameraShakeScale);
    }

    public override void _PhysicsProcess(double delta)
    {
        if (!IsInstanceValid(_spectatorTarget))
        {
            UpdateChaseTransform((float)delta, sampleCollision: true);
            return;
        }

        if (_spectatorTarget!.AppearanceClass == AircraftClassId.Titanclaw)
        {
            Vector3 origin = _spectatorTarget.GlobalPosition;
            Vector3 offset = ComputeFollowOffset(_smoothedFollowBasis, _currentDynamicPullback, flagship: true);
            _spectatorCameraClearance = GetFlagshipCameraClearance(origin + _smoothedFollowBasis.Y, origin + offset);
        }
    }

    public override void _Process(double delta)
    {
        // RemoteAircraftProxy updates its interpolated pose earlier in this render frame.
        if (IsInstanceValid(_spectatorTarget))
            UpdateChaseTransform((float)delta, sampleCollision: false);
    }

    public void AddShakeTrauma(float amount)
    {
        if (IsInstanceValid(_spectatorTarget) || ReduceCameraEffects || CameraShakeScale <= 0.001f)
        {
            return;
        }

        _shakeTrauma = Mathf.Clamp(_shakeTrauma + amount, 0.0f, 1.0f);
    }

    public void SetCameraShakeScale(float scale)
    {
        CameraShakeScale = Mathf.Clamp(scale, 0.0f, 1.0f);
        if (CameraShakeScale <= 0.01f)
        {
            _shakeTrauma = 0.0f;
            if (_camera != null)
            {
                _camera.HOffset = 0.0f;
                _camera.VOffset = 0.0f;
                _camera.RotationDegrees = Vector3.Zero;
            }
        }
    }

    public void SnapToTarget()
    {
        if (!IsInsideTree())
        {
            return;
        }
        if (_target == null)
        {
            BindTarget();
        }

        Node3D? target = IsInstanceValid(_spectatorTarget) ? _spectatorTarget : _target;
        if (target == null)
        {
            return;
        }

        _currentDynamicPullback = 0.0f;
        _hoverViewBlend = 0.0f;
        _shakeTrauma = 0.0f;
        _smoothedFollowBasis = ComputeStabilizedFollowBasis(target.GlobalTransform.Basis);
        GlobalTransform = ComputeCameraRigTransform(target, _smoothedFollowBasis, 0.0f, sampleCollision: false);
        if (_camera != null)
        {
            _camera.Fov = BaseFov;
            _camera.HOffset = 0.0f;
            _camera.VOffset = 0.0f;
            _camera.RotationDegrees = Vector3.Zero;
        }
    }

    public void SetSpectatorTarget(RemoteAircraftProxy? target)
    {
        if (_spectatorTarget == target) return;
        _spectatorTarget = target;
        _spectatorCameraClearance = 1f;
        SnapToTarget();
    }

    private void BindTarget()
    {
        if (_target != null)
        {
            return;
        }

        _target = GetNodeOrNull<PlayerAircraft>(TargetPath);
        if (_target != null)
        {
            _target.Respawned += OnTargetRespawned;
        }
    }

    private void OnTargetRespawned(string _reason)
    {
        SnapToTarget();
    }

    private void UpdateChaseTransform(float dt, bool sampleCollision)
    {
        if (_target == null)
        {
            BindTarget();
            if (_target == null)
            {
                return;
            }
        }

        Node3D target = IsInstanceValid(_spectatorTarget) ? _spectatorTarget! : _target;
        float safeDt = Mathf.Max(dt, 0.001f);
        float effectsMult = ReduceCameraEffects ? 0.2f : Mathf.Clamp(CameraEffectsScale, 0.0f, 1.0f);
        bool boosting = target == _target && _target.State.IsBoosting && _target.CombatState.IsAlive;
        bool hoverView = target == _target && _target.IsHovering;
        _hoverViewBlend = Mathf.MoveToward(_hoverViewBlend, hoverView ? 1f : 0f, safeDt * 3f);

        float targetPullback = boosting ? BoostDistancePullback * effectsMult : 0.0f;
        float fovBlend = 1.0f - Mathf.Exp(-FovSharpness * safeDt);
        _currentDynamicPullback = Mathf.Lerp(_currentDynamicPullback, targetPullback, fovBlend);

        Basis desiredFollowBasis = ComputeStabilizedFollowBasis(target.GlobalTransform.Basis);
        if (hoverView)
        {
            Vector2 look = _target.HoverLookRadians;
            desiredFollowBasis = desiredFollowBasis.Rotated(Vector3.Up, -look.X);
            desiredFollowBasis = desiredFollowBasis.Rotated(desiredFollowBasis.X, -look.Y);
        }
        float rotBlend = 1.0f - Mathf.Exp(-RotationSharpness * safeDt);
        Quaternion curQuat = _smoothedFollowBasis.Orthonormalized().GetRotationQuaternion();
        Quaternion dstQuat = desiredFollowBasis.Orthonormalized().GetRotationQuaternion();
        _smoothedFollowBasis = new Basis(curQuat.Slerp(dstQuat, rotBlend)).Orthonormalized();

        GlobalTransform = ComputeCameraRigTransform(
            target,
            _smoothedFollowBasis,
            _currentDynamicPullback,
            sampleCollision);

        if (_camera != null)
        {
            float targetFov = BaseFov + (boosting ? BoostFovIncrease * effectsMult : 0.0f);
            _camera.Fov = Mathf.Lerp(_camera.Fov, targetFov, fovBlend);

            // Apply damped quadratic trauma shake on child Camera3D local offsets
            if (_shakeTrauma > 0.001f && !ReduceCameraEffects && CameraShakeScale > 0.001f)
            {
                _shakeClock += safeDt * 34.0f;
                float intensity = _shakeTrauma * _shakeTrauma * CameraShakeScale;
                _camera.HOffset = Mathf.Sin(_shakeClock * 1.13f) * 0.28f * intensity;
                _camera.VOffset = Mathf.Cos(_shakeClock * 1.47f) * 0.24f * intensity;
                _camera.RotationDegrees = new Vector3(
                    0.0f,
                    0.0f,
                    Mathf.Sin(_shakeClock * 0.91f) * 1.6f * intensity);
                _shakeTrauma = Mathf.Max(0.0f, _shakeTrauma - safeDt * 2.4f);
            }
            else
            {
                _shakeTrauma = 0.0f;
                _camera.HOffset = 0.0f;
                _camera.VOffset = 0.0f;
                _camera.RotationDegrees = Vector3.Zero;
            }
        }
    }

    private Basis ComputeStabilizedFollowBasis(Basis rawPlaneBasis)
    {
        Basis planeBasis = rawPlaneBasis.Orthonormalized();
        Vector3 forward = (-planeBasis.Z).Normalized();
        Vector3 planeUp = planeBasis.Y.Normalized();

        float verticality = Mathf.Abs(forward.Dot(Vector3.Up));
        float effectiveHorizonWeight = HorizonLockWeight * (1.0f - Mathf.SmoothStep(0.70f, 0.96f, verticality));
        Vector3 blendedUp = planeUp.Lerp(Vector3.Up, effectiveHorizonWeight);
        if (blendedUp.LengthSquared() < 0.001f || Mathf.Abs(forward.Dot(blendedUp.Normalized())) > 0.985f)
        {
            blendedUp = planeUp;
        }

        return Basis.LookingAt(forward, blendedUp.Normalized());
    }

    private Transform3D ComputeCameraRigTransform(Node3D target, Basis followBasis, float extraPullback, bool sampleCollision)
    {
        Vector3 aircraftOrigin = target.GlobalPosition;
        bool flagship = target switch
        {
            PlayerAircraft pilot => pilot.SelectedClassId == AircraftClassId.Titanclaw,
            RemoteAircraftProxy proxy => proxy.AppearanceClass == AircraftClassId.Titanclaw,
            _ => false
        };
        Vector3 forward = (-followBasis.Z).Normalized();
        Vector3 up = followBasis.Y.Normalized();

        bool carrier = target is PlayerAircraft pilotCarrier && pilotCarrier.SelectedClassId == AircraftClassId.Colossus
            || target is RemoteAircraftProxy remoteCarrier && remoteCarrier.AppearanceClass == AircraftClassId.Colossus;
        if (carrier)
        {
            Vector3 origin = aircraftOrigin - forward * 660 + Vector3.Up * 180;
            return new Transform3D(Basis.LookingAt(aircraftOrigin + Vector3.Up * 25 - origin, Vector3.Up), origin);
        }
        Vector3 camOrigin = aircraftOrigin + ComputeFollowOffset(followBasis, extraPullback, flagship);
        Vector3 lookTarget = aircraftOrigin + forward * Mathf.Lerp(LookAheadDistance, 0f, _hoverViewBlend)
            + up * Mathf.Lerp(LookAboveNoseOffset, 1.1f, _hoverViewBlend);
        if (_hoverViewBlend > 0f && sampleCollision)
        {
            // The orbit can swing sideways into a cliff even when the aircraft is stationary.
            Vector3 pivot = aircraftOrigin + Vector3.Up;
            var ray = PhysicsRayQueryParameters3D.Create(pivot, camOrigin, 1u);
            var hit = GetWorld3D().DirectSpaceState.IntersectRay(ray);
            if (hit.TryGetValue("position", out Variant surface))
                camOrigin = surface.AsVector3() + (pivot - camOrigin).Normalized() * 0.85f;
        }
        if (flagship)
        {
            lookTarget += up * 1.35f;
            if (target is ICombatActor actor)
                lookTarget += actor.CombatVelocity.LimitLength(350f) * 0.11f;
            Vector3 pivot = aircraftOrigin + up;
            float clearance = sampleCollision ? GetFlagshipCameraClearance(pivot, camOrigin) : _spectatorCameraClearance;
            camOrigin = pivot.Lerp(camOrigin, clearance);
        }
        Vector3 viewDir = (lookTarget - camOrigin).Normalized();

        Basis camBasis = Basis.LookingAt(viewDir, up);
        return new Transform3D(camBasis, camOrigin);
    }

    private Vector3 ComputeFollowOffset(Basis followBasis, float extraPullback, bool flagship)
    {
        float distance = (FollowDistance + extraPullback) * (flagship ? 3f : 1f);
        float height = FollowHeight * (flagship ? 3.2f : 1f);
        return followBasis.Z * distance + followBasis.Y * height;
    }

    private float GetFlagshipCameraClearance(Vector3 pivot, Vector3 cameraOrigin)
    {
        var ray = PhysicsRayQueryParameters3D.Create(pivot, cameraOrigin, 9u);
        var hit = GetWorld3D().DirectSpaceState.IntersectRay(ray);
        if (!hit.TryGetValue("position", out Variant hitPosition)) return 1f;

        float clearDistance = pivot.DistanceTo(hitPosition.AsVector3()) - 0.6f;
        return Mathf.Clamp(clearDistance / Mathf.Max(pivot.DistanceTo(cameraOrigin), 0.001f), 0f, 1f);
    }
}
