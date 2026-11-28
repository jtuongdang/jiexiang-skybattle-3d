using System.Collections.Generic;
using Godot;

namespace SkyBattle3D.Flight;

/// <summary>Materials and exhaust-adjacent contrails. Original GLB geometry stays intact.</summary>
public partial class ApexAircraftEffects : Node3D
{
    private static Texture2D? _microNormal;
    private readonly List<ShaderMaterial> _energyMaterials = new();
    private readonly List<GpuParticles3D> _contrails = new();
    private bool _boosting;
    private bool _pink;
    private MeshInstance3D? _pinkShield;
    private bool _ability;
    public bool IsBoosting => _boosting;

    public void Configure(Node3D model, bool hangar, bool pink = false)
    {
        _pink = pink;
        _microNormal ??= new NoiseTexture2D
        {
            Width = 256, Height = 256, AsNormalMap = true, BumpStrength = 0.08f,
            Noise = new FastNoiseLite { Frequency = 0.12f, FractalOctaves = 2 }
        };
        TuneMaterials(model, darkenApexHull: !pink && !hangar);
        if (pink && !hangar)
        {
            _pinkShield = new MeshInstance3D
            {
                Name = "PinkPhantomShield",
                Mesh = new SphereMesh { Radius = 0.5f, Height = 1.0f, RadialSegments = 32, Rings = 16 },
                Scale = new Vector3(38, 14, 34),
                MaterialOverride = new ShaderMaterial { Shader = GD.Load<Shader>("res://shaders/PinkPhantomShield.gdshader") },
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off, Visible = false
            };
            AddChild(_pinkShield);
        }
        if (hangar) return;
        foreach (string name in pink ? new[] { "Wingtip_L", "Wingtip_R" } : new[] { "VFX_Wingtip_L", "VFX_Wingtip_R" })
        {
            if (model.FindChild(name, owned: false) is not Node3D anchor) continue;
            var material = new StandardMaterial3D
            {
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
                BlendMode = BaseMaterial3D.BlendModeEnum.Add,
                BillboardMode = BaseMaterial3D.BillboardModeEnum.Enabled,
                AlbedoColor = pink ? new Color(1.0f, 0.22f, 0.65f, 0.18f) : new Color(0.25f, 0.36f, 1.0f, 0.18f)
            };
            var trail = new GpuParticles3D
            {
                Name = name + "_QuantumContrail", Amount = 28, Lifetime = 0.55,
                LocalCoords = false, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                ProcessMaterial = new ParticleProcessMaterial
                {
                    Direction = Vector3.Back, Spread = 1.0f, Gravity = Vector3.Zero,
                    InitialVelocityMin = 4, InitialVelocityMax = 10,
                    ScaleMin = 0.25f, ScaleMax = 0.65f,
                    ColorRamp = new GradientTexture1D
                    {
                        Gradient = new Gradient
                        {
                            Colors = new[] { new Color(1, 1, 1, 0), new Color(1, 1, 1, 0.5f), new Color(1, 1, 1, 0) },
                            Offsets = new[] { 0.0f, 0.15f, 1.0f }
                        }
                    }
                },
                DrawPass1 = new QuadMesh { Size = new Vector2(0.18f, 0.5f), Material = material },
                VisibilityAabb = new Aabb(new Vector3(-20, -10, -100), new Vector3(40, 20, 150))
            };
            anchor.AddChild(trail);
            _contrails.Add(trail);
        }
    }

    private void TuneMaterials(Node root, bool darkenApexHull)
    {
        if (root is MeshInstance3D mesh && mesh.Mesh != null)
        {
            mesh.LodBias = 0.65f;
            for (int i = 0; i < mesh.Mesh.GetSurfaceCount(); i++)
            {
                if (mesh.GetActiveMaterial(i) is not StandardMaterial3D original) continue;
                string name = original.ResourceName;
                if (name.Contains("Plasma") || name.Contains("Core_") || name == "Electric_Blue" || name == "Apex_Ice" || (_pink && (name == "Neon_Pink" || name.StartsWith("Plasma_"))))
                {
                    var energy = new ShaderMaterial { Shader = GD.Load<Shader>("res://shaders/ApexEnergy.gdshader") };
                    energy.SetShaderParameter("energy_color", original.AlbedoColor);
                    mesh.SetSurfaceOverrideMaterial(i, energy);
                    _energyMaterials.Add(energy);
                }
                else
                {
                    var material = (StandardMaterial3D)original.Duplicate();
                    material.NormalEnabled = true;
                    material.NormalTexture = _microNormal;
                    material.NormalScale = 0.12f;
                    if (darkenApexHull)
                    {
                        Color tint = name switch
                        {
                            "Apex_Chrome" or "Palladium" or "Titanium" => new Color(0.76f, 0.82f, 0.94f),
                            "Dark_Titanium" or "Blue_Steel" => new Color(0.77f, 0.86f, 1.0f),
                            "Apex_Iridium" or "Violet_Alloy" => new Color(0.86f, 0.76f, 0.98f),
                            _ => Colors.White
                        };
                        material.AlbedoColor *= tint;
                    }
                    if (_pink && name == "Pearl_White")
                    {
                        material.ClearcoatEnabled = true;
                        material.Clearcoat = 0.55f;
                        material.ClearcoatRoughness = 0.18f;
                    }
                    if (!_pink && name == "Canopy")
                    {
                        material.AlbedoColor = new Color(0.025f, 0.13f, 0.35f);
                        material.EmissionEnabled = true;
                        material.Emission = new Color(0.015f, 0.18f, 0.65f);
                        material.EmissionEnergyMultiplier = 0.65f;
                        material.Roughness = 0.12f;
                    }
                    mesh.SetSurfaceOverrideMaterial(i, material);
                }
            }
        }
        foreach (Node child in root.GetChildren())
            if (child != this) TuneMaterials(child, darkenApexHull);
    }

    public void SetEnergyState(bool boosting, bool ability)
    {
        if (_boosting == boosting && _ability == ability) return;
        _boosting = boosting;
        _ability = ability;
        if (_pinkShield != null) _pinkShield.Visible = ability;
        float power = ability ? 3.6f : boosting ? 2.8f : 1.0f;
        foreach (var material in _energyMaterials) material.SetShaderParameter("power", power);
        foreach (var trail in _contrails) trail.Lifetime = boosting ? 0.95 : 0.55;
    }

    public override void _Process(double delta)
    {
        var camera = GetViewport().GetCamera3D();
        bool close = camera != null && GlobalPosition.DistanceSquaredTo(camera.GlobalPosition) < 500 * 500;
        foreach (var trail in _contrails) trail.Emitting = close && IsVisibleInTree();
    }
}
