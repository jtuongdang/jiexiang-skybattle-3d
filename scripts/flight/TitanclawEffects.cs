using System.Collections.Generic;
using Godot;
using SkyBattle3D.Combat;

namespace SkyBattle3D.Flight;

/// <summary>Runtime overlays over the original PBR materials, and three independently mounted reactor effects.</summary>
public partial class TitanclawEffects : Node3D
{
    private readonly List<(Node3D Mount, MeshInstance3D Exhaust, MeshInstance3D Ring, GpuParticles3D Wake, AudioStreamPlayer3D Hum)> _engines = new();
    private readonly List<ShaderMaterial> _flows = new();
    private StandardMaterial3D? _plasma;
    private MeshInstance3D? _field;
    private StandardMaterial3D? _fieldMaterial;
    private AudioStreamPlayer3D? _cue;
    private static AudioStreamWav? _sharedHum;
    private static AudioStreamWav[]? _sharedAbilitySounds;
    private Node3D? _model;
    private GpuParticles3D? _crownSparks;
    private static readonly Vector3[] CrownTips =
    [
        new(-13.8f, 21.7f, -122), new(13.8f, 21.7f, -122),
        new(-15, 24.3f, -136), new(15, 24.3f, -136),
        new(-13.5f, 25.6f, -150), new(13.5f, 25.6f, -150),
        new(-8.7f, 20.2f, -154.7f), new(8.7f, 20.2f, -154.7f), new(0, 19.5f, -150)
    ];
    private TitanclawReactorSnapshot _previous;
    private float _power;
    private float _time;

    public void Configure(Node3D imported, bool hangar)
    {
        _model = imported;
        Shader shader = GD.Load<Shader>("res://shaders/TitanclawMagma.gdshader");
        var overrides = new Dictionary<(Material, bool), Material>();
        AddMagmaOverlays(imported, shader, overrides);

        _plasma = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            BlendMode = BaseMaterial3D.BlendModeEnum.Add,
            AlbedoColor = new Color(1f, 0.14f, 0.025f, 0.55f),
            EmissionEnabled = true
        };
        var ringMesh = new TorusMesh { InnerRadius = 0.25f, OuterRadius = 0.32f, Rings = 24, RingSegments = 6 };
        var exhaustMesh = new CylinderMesh { TopRadius = 0.05f, BottomRadius = 0.28f, Height = 1.7f, RadialSegments = 10 };
        var sparkMesh = new BoxMesh { Size = new Vector3(0.038f, 0.038f, 0.33f), Material = _plasma };
        AudioStreamWav loop = _sharedHum ??= MakeReactorSound(1f, 52f, loop: true);

        foreach (string suffix in new[] { "L", "C", "R" })
        {
            if (imported.FindChild($"EngineMount_{suffix}", owned: false) is not Node3D socket)
            {
                GD.PushError($"Titanclaw GLB engine anchor {suffix} is missing.");
                continue;
            }

            var mount = new Node3D { Name = $"OmegaEngine_{suffix}" };
            AddChild(mount);
            mount.Position = ToLocal(socket.GlobalPosition);
            var exhaust = new MeshInstance3D
            {
                Name = "PlasmaExhaust", Mesh = exhaustMesh, MaterialOverride = _plasma, Visible = false,
                Position = new Vector3(0, 0, 0.84f), RotationDegrees = new Vector3(90f, 0, 0),
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            };
            mount.AddChild(exhaust);
            var ring = new MeshInstance3D
            {
                Name = "ReactorRing", Mesh = ringMesh, MaterialOverride = _plasma,
                RotationDegrees = new Vector3(90f, 0, 0),
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            };
            mount.AddChild(ring);
            var wake = new GpuParticles3D
            {
                Name = "PlasmaTrail", Amount = hangar ? 16 : 12, Lifetime = 0.42,
                Emitting = false, LocalCoords = false, DrawPass1 = sparkMesh,
                VisibilityAabb = new Aabb(-Vector3.One * 5, Vector3.One * 10),
                ProcessMaterial = new ParticleProcessMaterial
                {
                    Direction = Vector3.Back, Spread = 9, Gravity = Vector3.Zero,
                    InitialVelocityMin = 4f, InitialVelocityMax = 15f, ScaleMin = 0.5f, ScaleMax = 1.4f
                }
            };
            mount.AddChild(wake);
            var hum = new AudioStreamPlayer3D { Stream = loop, VolumeDb = -32, MaxDistance = 95f, UnitSize = 12f };
            mount.AddChild(hum);
            _engines.Add((mount, exhaust, ring, wake, hum));
        }

        _fieldMaterial = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            BlendMode = BaseMaterial3D.BlendModeEnum.Add,
            AlbedoColor = new Color(1f, 0.16f, 0.025f, 0.42f)
        };
        _field = new MeshInstance3D
        {
            Name = "OmegaField", Visible = false,
            Mesh = new TorusMesh { InnerRadius = 0.96f, OuterRadius = 1f, Rings = 64, RingSegments = 6, Material = _fieldMaterial },
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        };
        AddChild(_field);
        _crownSparks = new GpuParticles3D
        {
            Name = "DragonCrownSparks", Amount = 11, Lifetime = 0.25, Emitting = false,
            LocalCoords = false, DrawPass1 = sparkMesh,
            VisibilityAabb = new Aabb(-Vector3.One * 2, Vector3.One * 4),
            ProcessMaterial = new ParticleProcessMaterial
            {
                Direction = Vector3.Up, Spread = 45, InitialVelocityMin = 2f, InitialVelocityMax = 7f,
                Gravity = new Vector3(0, -3, 0), ScaleMin = 0.2f, ScaleMax = 0.55f
            }
        };
        AddChild(_crownSparks);
        _sharedAbilitySounds ??= [MakeReactorSound(0.65f, 70f), MakeReactorSound(0.85f, 102f), MakeReactorSound(1.9f, 36f)];
        _cue = new AudioStreamPlayer3D { Name = "ReactorCue", MaxDistance = 240, UnitSize = 28, VolumeDb = -5 };
        AddChild(_cue);
    }

    private void AddMagmaOverlays(Node node, Shader shader, Dictionary<(Material, bool), Material> overrides)
    {
        if (node is MeshInstance3D { Mesh: { } mesh } instance)
        {
            bool crown = node.Name.ToString().Contains("Dragon_Crown");
            for (int i = 0; i < mesh.GetSurfaceCount(); i++)
            {
                if (mesh.SurfaceGetMaterial(i) is not StandardMaterial3D { EmissionEnabled: true } material) continue;
                if (!overrides.TryGetValue((material, crown), out Material? runtime))
                {
                    var flow = new ShaderMaterial { Shader = shader };
                    flow.SetShaderParameter("crown_surface", crown);
                    var copy = (StandardMaterial3D)material.Duplicate();
                    copy.NextPass = flow;
                    overrides[(material, crown)] = runtime = copy;
                    _flows.Add(flow);
                }
                instance.SetSurfaceOverrideMaterial(i, runtime);
            }
        }
        foreach (Node child in node.GetChildren()) AddMagmaOverlays(child, shader, overrides);
    }

    public void Update(float throttle, bool boosting, TitanclawReactorSnapshot reactor, float hull, float dt, bool showcase)
    {
        _time += dt;
        bool critical = hull < 0.27f;
        bool energetic = reactor.Dominion > 0 || reactor.Crown > 0 || reactor.Singularity > 0;
        float target = boosting ? 1.9f : 0.18f + throttle * 0.42f + (energetic ? 0.66f : 0f);
        _power = Mathf.Lerp(_power, target, 1f - Mathf.Exp(-5f * dt));
        float crown = reactor.Crown > 0 ? Mathf.Clamp((TitanclawDefinition.Ability(TitanclawAbility.Crown).Duration - reactor.Crown) * 1.7f, 0f, 1f)
            : showcase ? Mathf.Clamp((_time - 0.35f) * 0.36f, 0f, 1f) : 0f;
        foreach (ShaderMaterial flow in _flows)
        {
            flow.SetShaderParameter("reactor", _power);
            flow.SetShaderParameter("overdrive", boosting ? 1f : 0f);
            flow.SetShaderParameter("critical", critical ? 1f : 0f);
            flow.SetShaderParameter("crown", crown);
        }

        if (_plasma != null)
        {
            _plasma.Emission = boosting ? new Color(1f, 0.60f, 0.18f) : new Color(1f, 0.08f, 0.01f);
            _plasma.EmissionEnergyMultiplier = 1f + _power * 2f;
        }
        Camera3D? camera = GetViewport().GetCamera3D();
        bool near = showcase || camera == null || camera.GlobalPosition.DistanceSquaredTo(GlobalPosition) < 360f * 360f;
        if (_crownSparks != null && _model != null)
        {
            _crownSparks.Emitting = near && reactor.Crown > 0f && crown < 1f;
            if (_crownSparks.Emitting)
            {
                int index = Mathf.Min(CrownTips.Length - 1, Mathf.FloorToInt(crown * CrownTips.Length));
                _crownSparks.Position = ToLocal(_model.ToGlobal(CrownTips[index]));
            }
        }
        foreach (var engine in _engines)
        {
            engine.Exhaust.Scale = new Vector3(1f, 0.48f + _power * 1.9f, 1f);
            float ringScale = 0.9f + _power * 0.17f + Mathf.Sin(_time * 5f + engine.Mount.Position.X) * 0.08f;
            engine.Ring.Scale = Vector3.One * ringScale;
            engine.Wake.Emitting = near && (boosting || critical || throttle > 0.68f);
            if (near && !engine.Hum.Playing && DisplayServer.GetName() != "headless")
                engine.Hum.Play(Mathf.PosMod(engine.Mount.Position.X * 0.17f, 1f));
            if (!near && engine.Hum.Playing) engine.Hum.Stop();
            engine.Hum.VolumeDb = -30f + _power * 6f;
            engine.Hum.PitchScale = 0.85f + _power * 0.31f;
        }

        if (_field != null && _fieldMaterial != null)
        {
            _field.Visible = reactor.Dominion > 0 || reactor.Singularity > 0;
            float range = TitanclawDefinition.Ability(TitanclawAbility.Dominion).Range;
            if (reactor.Singularity > 0)
            {
                var spec = TitanclawDefinition.Ability(TitanclawAbility.Singularity);
                range = reactor.Singularity > TitanclawDefinition.SingularityRelease
                    ? Mathf.Lerp(9f, spec.Range, 1f - reactor.Singularity / spec.Duration)
                    : Mathf.Lerp(spec.Range, 90f, reactor.Singularity / TitanclawDefinition.SingularityRelease);
            }
            _field.Scale = new Vector3(range, 1f, range);
            _fieldMaterial.AlbedoColor = new Color(1f, reactor.Singularity > 0 ? 0.42f : 0.10f, 0.025f, 0.27f);
        }
        if (near && _cue != null && _sharedAbilitySounds != null && DisplayServer.GetName() != "headless")
        {
            int sound = reactor.Singularity > _previous.Singularity + 0.3f ? 2
                : reactor.Crown > _previous.Crown + 0.3f ? 1
                : reactor.Dominion > _previous.Dominion + 0.3f ? 0 : -1;
            if (sound >= 0)
            {
                _cue.Stream = _sharedAbilitySounds[sound];
                _cue.Play();
            }
        }
        _previous = reactor;
    }

    private static AudioStreamWav MakeReactorSound(float duration, float frequency, bool loop = false)
    {
        const int rate = 22050;
        int frames = Mathf.RoundToInt(duration * rate);
        byte[] bytes = new byte[frames * 2];
        for (int i = 0; i < frames; i++)
        {
            float time = i / (float)rate;
            float phase = Mathf.Tau * (frequency * time + (loop ? 0f : time * time * 65f));
            float pulse = (Mathf.Sin(phase) * 0.47f + Mathf.Sin(phase * 2f) * 0.2f +
                Mathf.Sin(phase * 3f + Mathf.Sin(time * Mathf.Tau * 4f) * 0.65f) * 0.13f);
            float envelope = loop ? 0.7f : Mathf.Sin(Mathf.Pi * (i / (float)frames));
            short value = (short)(pulse * envelope * short.MaxValue);
            bytes[i * 2] = (byte)value;
            bytes[i * 2 + 1] = (byte)(value >> 8);
        }
        return new AudioStreamWav
        {
            Format = AudioStreamWav.FormatEnum.Format16Bits, MixRate = rate, Data = bytes,
            LoopMode = loop ? AudioStreamWav.LoopModeEnum.Forward : AudioStreamWav.LoopModeEnum.Disabled,
            LoopEnd = frames
        };
    }
}
