using Godot;
using SkyBattle3D.Flight;

namespace SkyBattle3D.Combat;

/// <summary>
/// Mount LaserBeam.tscn on a Node3D hardpoint with local -Z pointing out of the muzzle.
/// Call StepTrigger once per physics tick with the pilot's held input. ResetWeapon cancels
/// the beam on respawn or when leaving combat. Connect CameraShakeRequested to the chase rig.
/// </summary>
public partial class LaserWeapon : Node3D
{
    [Signal] public delegate void CameraShakeRequestedEventHandler(float trauma);

    [Export(PropertyHint.Range, "0.01,5,0.01")] public float ChargeTime { get; set; } = 0.6f;
    [Export(PropertyHint.Range, "0.01,10,0.01")] public float MaxDuration { get; set; } = 3.0f;
    [Export(PropertyHint.Range, "0,1000,1")] public float DamagePerSecond { get; set; } = 250.0f;
    [Export(PropertyHint.Range, "1,5000,1")] public float MaxRange { get; set; } = 1000.0f;

    private const float GrowTime = 0.08f;

    private RayCast3D _ray = null!;
    private Node3D _beam = null!;
    private MeshInstance3D _aura = null!;
    private Node3D _muzzle = null!;
    private MeshInstance3D _orb = null!;
    private MeshInstance3D[] _rings = null!;
    private GpuParticles3D _muzzleSparks = null!;
    private Node3D _impact = null!;
    private OmniLight3D _impactLight = null!;
    private StandardMaterial3D _impactMaterial = null!;
    private GpuParticles3D _impactSparks = null!;
    private StandardMaterial3D? _orbMaterial;
    private StandardMaterial3D? _ringMaterial;
    private StandardMaterial3D? _sparkMaterial;
    private Color _impactColor = new(0.76f, 0.56f, 1.0f);
    private CombatSimulation? _combat;
    private PlayerAircraft? _shooter;
    private int _remoteShooterId = -1;
    private readonly LaserFireCycle _cycle = new();
    private readonly HeavyLaserCycle _heavyCycle = new();
    private HeavyAircraftTuning? _heavy;
    private float _beamScale = 1f;
    private LaserFirePhase _visualPhase;
    private float _beamLength;
    private float _beamRadius;
    private float _cooldownStartRadius;
    private bool _hitCounted;

    public LaserFirePhase State => _heavy != null ? _heavyCycle.Phase : _cycle.Phase;

    public override void _Ready()
    {
        _ray = GetNode<RayCast3D>("RayCast3D");
        _beam = GetNode<Node3D>("BeamContainer");
        _aura = GetNode<MeshInstance3D>("BeamContainer/OuterAura");
        _muzzle = GetNode<Node3D>("MuzzleVFX");
        _orb = GetNode<MeshInstance3D>("MuzzleVFX/ChargeOrb");
        _rings = [
            GetNode<MeshInstance3D>("MuzzleVFX/ShockwaveRings/Ring1"),
            GetNode<MeshInstance3D>("MuzzleVFX/ShockwaveRings/Ring2"),
            GetNode<MeshInstance3D>("MuzzleVFX/ShockwaveRings/Ring3")
        ];
        _muzzleSparks = GetNode<GpuParticles3D>("MuzzleVFX/MuzzleParticles");
        _impact = GetNode<Node3D>("ImpactVFX");
        _impactLight = GetNode<OmniLight3D>("ImpactVFX/ImpactFlare/FlashLight");
        var flare = GetNode<MeshInstance3D>("ImpactVFX/ImpactFlare/Flash");
        _impactMaterial = (StandardMaterial3D)flare.MaterialOverride.Duplicate();
        flare.MaterialOverride = _impactMaterial;
        _impactSparks = GetNode<GpuParticles3D>("ImpactVFX/ImpactSparks");
        ResetWeapon();
    }

    internal void BindToAircraft(PlayerAircraft shooter, CombatSimulation combat)
    {
        _shooter = shooter;
        _combat = combat;
        _ray.AddException(shooter);
    }

    internal void BindRemoteAudio(CombatSimulation combat, int actorId)
    {
        _combat = combat;
        _remoteShooterId = actorId;
    }

    internal void ApplySpec(TrainingLaserSpec spec)
    {
        ChargeTime = spec.ChargeSeconds;
        MaxDuration = spec.MaxDurationSeconds;
        DamagePerSecond = spec.DamagePerSecond;
        MaxRange = spec.MaxRangeMeters;
        _heavy = spec.Heavy;
        _beamScale = spec.Heavy?.BeamScale ?? 1f;
        ChargeTime = spec.Heavy?.LockSeconds ?? spec.ChargeSeconds;
        SetEffectColor(spec.Heavy is { } heavy ? new Color(heavy.Color) : spec.Color);
        ConfigureHeavyLayers();
    }

    private void SetEffectColor(Color color)
    {
        if (_orbMaterial == null)
        {
            // Keep material changes local to this weapon instance. Both particle systems share its spark mesh.
            _orbMaterial = (StandardMaterial3D)_orb.GetActiveMaterial(0).Duplicate();
            _orb.MaterialOverride = _orbMaterial;
            _ringMaterial = (StandardMaterial3D)_rings[0].GetActiveMaterial(0).Duplicate();
            foreach (MeshInstance3D ring in _rings) ring.MaterialOverride = _ringMaterial;
            var sparkMesh = (BoxMesh)_muzzleSparks.DrawPass1.Duplicate();
            _sparkMaterial = (StandardMaterial3D)sparkMesh.Material.Duplicate();
            sparkMesh.Material = _sparkMaterial;
            _muzzleSparks.DrawPass1 = sparkMesh;
            _impactSparks.DrawPass1 = sparkMesh;
        }

        _aura.SetInstanceShaderParameter("primary_color", color);
        Color bright = color.Lerp(Colors.White, 0.48f);
        _orbMaterial.AlbedoColor = bright;
        _orbMaterial.Emission = color;
        _ringMaterial!.AlbedoColor = new Color(bright, 0.58f);
        _ringMaterial.Emission = color;
        _sparkMaterial!.AlbedoColor = bright;
        _sparkMaterial.Emission = color;
        _impactColor = bright;
        _impactMaterial.Emission = color;
        _impactLight.LightColor = color.Lerp(Colors.White, 0.22f);
    }

    public void StepTrigger(bool held, float dt)
    {
        if (dt <= 0.0f) return;
        if (_heavy != null && _combat != null && _shooter != null)
        {
            bool fired = _heavyCycle.Step(held, dt, _shooter, _combat, _ray, _heavy);
            if (fired) EmitSignal(SignalName.CameraShakeRequested, 0.24f);
            if (_heavyCycle.Sample is { } sample)
                RenderLaser(sample.Phase, sample.Elapsed, sample.Endpoint, sample.Normal);
            else RenderLaser(LaserFirePhase.Idle, 0, default, default);
            return;
        }

        LaserFirePhase previous = _cycle.Phase;
        float damageTime = _cycle.Step(held, dt, ChargeTime, MaxDuration);
        bool ignited = previous != LaserFirePhase.Firing && _cycle.Phase == LaserFirePhase.Firing;
        if (ignited)
        {
            _ray.Enabled = true;
            _hitCounted = false;
            if (_shooter != null) _combat?.BeginLaser(_shooter);
            EmitSignal(SignalName.CameraShakeRequested, 0.11f);
        }

        if (_cycle.Phase == LaserFirePhase.Firing || damageTime > 0f)
        {
            LaserRayHit hit = LaserRayHit.Trace(_ray, MaxRange, _combat?.HasOcean ?? true);
            RenderLaser(LaserFirePhase.Firing, _cycle.Phase == LaserFirePhase.Firing ? _cycle.Elapsed : MaxDuration,
                hit.Endpoint, hit.Normal);
            if (hit.Collider != null && damageTime > 0f)
                ApplyDamage(hit.Collider, hit.Endpoint, DamagePerSecond * damageTime);
        }
        if (_cycle.Phase != LaserFirePhase.Firing)
        {
            _ray.Enabled = false;
            RenderLaser(_cycle.Phase, _cycle.Elapsed, default, default);
        }
    }

    public void ResetWeapon()
    {
        _cycle.Reset();
        _heavyCycle.Reset();
        _ray.Enabled = false;
        HideVisuals();
    }

    private void HideVisuals()
    {
        SetVisualPhase(LaserFirePhase.Idle, 0f);
        _beamRadius = 0f;
        _beam.Hide();
        _muzzle.Hide();
        _muzzleSparks.Emitting = false;
        _impact.Hide();
        _impactSparks.Emitting = false;
    }

    internal void RenderLaser(LaserFirePhase phase, float elapsed, Vector3 endpoint, Vector3 normal)
    {
        if (phase == LaserFirePhase.Idle)
        {
            HideVisuals();
            return;
        }

        switch (phase)
        {
            case LaserFirePhase.Charging:
                SetChargeVisuals(elapsed);
                break;
            case LaserFirePhase.Firing:
                _muzzle.Show();
                _muzzleSparks.Emitting = true;
                RenderFiring(elapsed, endpoint, normal);
                break;
            case LaserFirePhase.Cooldown:
                if (_visualPhase != LaserFirePhase.Cooldown)
                {
                    _cooldownStartRadius = _beamRadius;
                    _muzzle.Hide();
                    _muzzleSparks.Emitting = false;
                    _impactSparks.Emitting = false;
                }

                float fade = 1f - Mathf.Clamp(elapsed / LaserFireCycle.FadeSeconds, 0f, 1f);
                SetBeamRadius(_cooldownStartRadius * fade);
                if (_impact.Visible)
                {
                    SetImpactIntensity(fade);
                    if (fade <= 0f) _impact.Hide();
                }
                break;
        }
        SetVisualPhase(phase, elapsed);
    }

    private void SetVisualPhase(LaserFirePhase phase, float elapsed)
    {
        if (_visualPhase == phase) return;
        _visualPhase = phase;
        _combat?.EmitLaserPhase(_shooter?.ActorId ?? _remoteShooterId, phase, elapsed, ChargeTime);
    }

    private void SetChargeVisuals(float elapsed)
    {
        float charge = Mathf.Clamp(elapsed / Mathf.Max(0.01f, ChargeTime), 0f, 1f);
        _muzzle.Show();
        _orb.Scale = Vector3.One * Mathf.Lerp(0.3f, 1.65f, charge);
        for (int i = 0; i < _rings.Length; i++)
        {
            Node3D ring = _rings[i];
            ring.Show();
            float radius = Mathf.Lerp(1.9f + i * 0.3f, 0.55f + i * 0.12f, charge);
            ring.Scale = Vector3.One * radius;
            ring.Rotation = new Vector3(Mathf.Pi * 0.5f, Mathf.Sin(elapsed * (8.0f + i * 3.5f)) * 0.26f,
                elapsed * (4.0f + i * 2.0f));
        }
    }

    private void RenderFiring(float elapsed, Vector3 endpoint, Vector3 normal)
    {
        _beamLength = GlobalPosition.DistanceTo(endpoint);
        Vector3 aim = endpoint - GlobalPosition;
        if (!aim.IsZeroApprox())
        {
            Vector3 direction = aim.Normalized();
            Vector3 up = Mathf.Abs(direction.Y) > .96f ? Vector3.Right : Vector3.Up;
            _beam.GlobalBasis = Basis.LookingAt(direction, up);
        }
        UpdateHeavyElectricity(elapsed);
        _aura.SetInstanceShaderParameter("beam_length", _beamLength);

        float growth = Mathf.Clamp(elapsed / GrowTime, 0f, 1f);
        float pulse = 1f + 0.15f * Mathf.Sin(elapsed * 67f);
        SetBeamRadius(growth * pulse);
        _orb.Scale = Vector3.One * (0.75f + growth * 0.45f) * pulse;
        if (_heavy == null) foreach (Node3D ring in _rings) ring.Hide();

        if (!normal.IsZeroApprox())
            ShowImpact(endpoint, normal, growth);
        else
        {
            _impact.Hide();
            _impactSparks.Emitting = false;
        }
    }

    private void SetBeamRadius(float radius)
    {
        _beamRadius = radius;
        _beam.Visible = radius > 0.001f && _beamLength > 0.001f;
        if (_beam.Visible)
            _beam.Scale = new Vector3(radius * _beamScale, radius * _beamScale, _beamLength);
    }

    private void ShowImpact(Vector3 point, Vector3 normal, float brightness)
    {
        Vector3 up = Mathf.Abs(normal.Y) > 0.96f ? Vector3.Right : Vector3.Up;
        _impact.GlobalTransform = new Transform3D(Basis.LookingAt(normal, up), point);
        _impact.Show();
        _impactSparks.Emitting = true;
        SetImpactIntensity(brightness);
    }

    private void SetImpactIntensity(float brightness)
    {
        _impactLight.LightEnergy = 3.4f * brightness;
        _impactMaterial.AlbedoColor = new Color(_impactColor, brightness);
        _impactMaterial.EmissionEnergyMultiplier = 6.0f * brightness;
    }

    private void ApplyDamage(GodotObject? collider, Vector3 point, float damage)
    {
        if (collider is ICombatActor target && _combat != null && _shooter != null)
        {
            if (_combat.ApplyLaserDamage(_shooter, target, damage, point, !_hitCounted))
                _hitCounted = true;
        }
        else if (collider != null && collider.HasMethod("TakeDamage"))
        {
            // Standalone destructible props can supply a one-argument TakeDamage method.
            collider.Call("TakeDamage", damage);
        }
    }
}
