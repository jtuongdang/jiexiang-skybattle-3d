using System.Collections.Generic;
using Godot;
using SkyBattle3D.Combat;

namespace SkyBattle3D.Flight;

/// <summary>Nozzles and layered exhaust mounted at the authored GLB engine sockets.</summary>
public partial class HeavyEngineEffects : Node3D
{
    private readonly List<(Node3D Nozzle, MeshInstance3D Flame, MeshInstance3D Core)> _engines = new();
    private StandardMaterial3D _plasma = null!;
    private HeavyAircraftTuning _tuning = new();
    private Color? _exhaustTint;
    private float _power;
    private float _time;

    public void Configure(Node3D imported, HeavyAircraftTuning tuning, Color? exhaustTint = null)
    {
        _tuning = tuning;
        _exhaustTint = exhaustTint;
        var metal = new StandardMaterial3D { AlbedoColor = new Color("25303C"), Metallic = .85f, Roughness = .25f };
        _plasma = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            BlendMode = BaseMaterial3D.BlendModeEnum.Add,
            EmissionEnabled = true
        };
        var coreMaterial = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, EmissionEnabled = true,
            AlbedoColor = new Color(1, .9f, .65f), Emission = Colors.White, EmissionEnergyMultiplier = 7f
        };
        var pipe = new CylinderMesh
        {
            TopRadius = .36f, BottomRadius = .45f, Height = .7f,
            RadialSegments = 24, CapTop = false, CapBottom = false, Material = metal
        };
        var lip = new TorusMesh { InnerRadius = .30f, OuterRadius = .45f, Rings = 28, RingSegments = 8, Material = metal };
        var flame = new CylinderMesh { TopRadius = .015f, BottomRadius = .36f, Height = 1, RadialSegments = 16, Material = _plasma };
        var core = new CylinderMesh { TopRadius = .015f, BottomRadius = .16f, Height = 1, RadialSegments = 12, Material = coreMaterial };
        foreach (string suffix in new[] { "L", "C", "R" })
        {
            if (imported.FindChild($"EngineMount_{suffix}", owned: false) is not Node3D anchor) continue;
            var mount = new Node3D { Name = $"HeavyNozzle_{suffix}" };
            AddChild(mount);
            mount.Position = ToLocal(anchor.GlobalPosition);
            mount.AddChild(new MeshInstance3D
            {
                Name = "NozzleTube", Mesh = pipe, RotationDegrees = new Vector3(90, 0, 0),
                Position = new Vector3(0, 0, -.12f)
            });
            for (int ring = 0; ring < 3; ring++)
                mount.AddChild(new MeshInstance3D
                {
                    Name = $"NozzleLip{ring}", Mesh = lip, RotationDegrees = new Vector3(90, 0, 0),
                    Position = new Vector3(0, 0, -.3f + ring * .2f),
                    Scale = Vector3.One * (1 - ring * .07f)
                });
            var plume = new MeshInstance3D { Name = "OuterFlame", Mesh = flame, RotationDegrees = new Vector3(90, 0, 0), CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
            var inner = new MeshInstance3D { Name = "HotCore", Mesh = core, RotationDegrees = plume.RotationDegrees, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
            mount.AddChild(plume);
            mount.AddChild(inner);
            _engines.Add((mount, plume, inner));
        }
    }

    public void SetTuning(HeavyAircraftTuning tuning) => _tuning = tuning;

    public void Step(float throttle, bool boost, float dt, bool hangar)
    {
        _time += dt;
        float power = hangar ? .08f : Mathf.Lerp(.25f, 1f, Mathf.Clamp(throttle, 0, 1));
        if (boost && !hangar) power *= _tuning.BoostMultiplier;
        _power = Mathf.Lerp(_power, power, 1 - Mathf.Exp(-7 * dt));
        Color tint = _exhaustTint ?? new Color(_tuning.Color);
        _plasma.AlbedoColor = new Color(tint, .75f);
        _plasma.Emission = tint;
        _plasma.EmissionEnergyMultiplier = 3f + _power * 3f;
        foreach (var engine in _engines)
        {
            float expansion = _tuning.NozzleScale * (1 + _power * .12f);
            engine.Nozzle.Scale = Vector3.One * expansion;
            float length = _tuning.PlumeScale * _power * (1 + .08f * Mathf.Sin(_time * 49f));
            engine.Flame.Scale = new Vector3(1, length, 1);
            engine.Flame.Position = new Vector3(0, 0, length * .5f + .22f);
            engine.Core.Scale = new Vector3(1, length * .65f, 1);
            engine.Core.Position = new Vector3(0, 0, length * .325f + .22f);
        }
    }
}
