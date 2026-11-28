using System.Collections.Generic;
using Godot;
using SkyBattle3D.Settings;
using SkyBattle3D.World;

namespace SkyBattle3D.Hangar;

/// <summary>Dedicated presentation architecture for the flagship's full-detail model.</summary>
public partial class TitanclawShowcase : Node3D
{
    private readonly List<Light3D> _normalLights = new();
    private WorldEnvironment? _world;
    private Godot.Environment? _normalEnvironment;
    private Godot.Environment? _stage;
    private Node3D? _normalGeometry;
    private ReflectionProbe? _reflection;

    public void Configure(WorldEnvironment world, Node3D normalGeometry)
    {
        _world = world;
        _normalEnvironment = world.Environment;
        _normalGeometry = normalGeometry;
        foreach (Node child in GetParent().GetChildren())
            if (child is Light3D light) _normalLights.Add(light);

        _stage = new Godot.Environment
        {
            BackgroundMode = Godot.Environment.BGMode.Color,
            BackgroundColor = new Color("111520"),
            Sky = _normalEnvironment?.Sky,
            AmbientLightSource = Godot.Environment.AmbientSource.Color,
            AmbientLightColor = new Color("B8B5B2"),
            AmbientLightEnergy = 0.76f,
            ReflectedLightSource = Godot.Environment.ReflectionSource.Sky,
            TonemapMode = Godot.Environment.ToneMapper.Aces,
            GlowEnabled = true,
            GlowBlendMode = Godot.Environment.GlowBlendModeEnum.Screen,
            GlowIntensity = 0.36f,
            GlowHdrThreshold = 0.78f,
            FogEnabled = true,
            FogDensity = 0.0023f,
            FogLightColor = new Color("282939")
        };
        var graphite = new StandardMaterial3D { AlbedoColor = new Color("303541"), Metallic = 0.85f, Roughness = 0.35f };
        var dark = new StandardMaterial3D { AlbedoColor = new Color("171922"), Metallic = 0.48f, Roughness = 0.54f };
        var magma = new StandardMaterial3D
        {
            AlbedoColor = new Color("FD4024"), EmissionEnabled = true,
            Emission = new Color(1f, 0.095f, 0.023f), EmissionEnergyMultiplier = 3.8f
        };
        var strip = new StandardMaterial3D
        {
            AlbedoColor = new Color("C4E4FF"), EmissionEnabled = true,
            Emission = new Color(0.64f, 0.83f, 1f), EmissionEnergyMultiplier = 2.6f
        };
        Box("FoundryFloor", new Vector3(94, 0.45f, 100), new Vector3(0, -1.9f, -12), graphite);
        Box("RearBulkhead", new Vector3(94, 31, 1), new Vector3(0, 12, -37), dark);
        for (int x = -35; x <= 35; x += 10)
        {
            Box("StructuralRib", new Vector3(2.9f, 26, 4.2f), new Vector3(x, 9.5f, -29), graphite);
            Box("ThermalChannel", new Vector3(0.12f, 24, 0.14f), new Vector3(x + 1.15f, 9.5f, -26.8f), magma);
        }
        for (int level = 0; level < 3; level++)
        {
            float elevation = 3.0f + level * 5.8f;
            Box("MaintenanceDeck", new Vector3(84, 0.55f, 2f), new Vector3(0, elevation, -29), graphite);
            Box("DeckGuide", new Vector3(83, 0.11f, 0.11f), new Vector3(0, elevation + 0.22f, -27.92f), strip);
        }
        // Existing SkyBattle brand plate on the maintenance bulkhead.
        Vector3 platePosition = new(-13.8f, 10.1f, -27.15f);
        Box("FoundryBrandPlate", new Vector3(5.2f, 5.0f, 0.28f), platePosition, dark);
        Texture2D brand = GD.Load<Texture2D>("res://assets/icons/app_icon.png");
        AddChild(new Sprite3D
        {
            Name = "FoundryBrand",
            Texture = brand,
            PixelSize = 4.45f / brand.GetWidth(),
            Position = platePosition + Vector3.Back * 0.15f,
            Shaded = false
        });

        AddChild(new MeshInstance3D
        {
            Name = "FlagshipDais",
            Position = new Vector3(-1.1f, -1.56f, -0.45f),
            Mesh = new CylinderMesh { TopRadius = 15f, BottomRadius = 15.5f, Height = 0.52f, RadialSegments = 96, Material = graphite }
        });
        for (int ring = 0; ring < 3; ring++)
        {
            float radius = 11.4f + ring * 1.7f;
            AddChild(new MeshInstance3D
            {
                Name = $"FoundryRing_{ring}",
                Position = new Vector3(-1.1f, -1.29f, -0.45f),
                Mesh = new TorusMesh { InnerRadius = radius, OuterRadius = radius + 0.065f, Rings = 64, RingSegments = 6, Material = magma },
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            });
        }

        _reflection = new ReflectionProbe
        {
            Name = "FlagshipReflection", Size = new Vector3(38, 16, 40), Position = new Vector3(0, 3, 0),
            UpdateMode = ReflectionProbe.UpdateModeEnum.Once, BoxProjection = true, Intensity = 0.75f
        };
        AddChild(_reflection);
        AddChild(new DirectionalLight3D
        {
            Name = "FoundrySoftbox", RotationDegrees = new Vector3(-51, 31, 0),
            LightColor = new Color("C9E3FF"), LightEnergy = 1.8f
        });
        AddSpot("CrownKey", new Vector3(14, 12, 4), new Vector3(0, 0.3f, -6), new Color("FFF0DD"), 5.5f);
        AddSpot("EngineRim", new Vector3(-13, 6, -11), Vector3.Zero, new Color("FF4630"), 6.4f);
        AddSpot("DeckWhite", new Vector3(-11, 8, 12), Vector3.Zero, new Color("AFCFFF"), 4.0f);
        SetActive(false);
    }

    private void Box(string name, Vector3 size, Vector3 position, Material material) =>
        AddChild(new MeshInstance3D { Name = name, Mesh = new BoxMesh { Size = size, Material = material }, Position = position }, true);

    private void AddSpot(string name, Vector3 position, Vector3 target, Color color, float energy)
    {
        var light = new SpotLight3D
        {
            Name = name, Position = position, SpotAngle = 50, SpotRange = 44,
            LightColor = color, LightEnergy = energy, ShadowEnabled = false
        };
        AddChild(light);
        light.LookAt(target);
    }

    public void SetActive(bool active)
    {
        Visible = active;
        if (_reflection != null) _reflection.Visible = active;
        if (_normalGeometry != null) _normalGeometry.Visible = !active;
        foreach (Light3D light in _normalLights) light.Visible = !active;
        if (_world != null) _world.Environment = active ? _stage : _normalEnvironment;
        if (active)
        {
            bool high = UserSettings.GraphicsPreset == GraphicsQualityPreset.High;
            GetViewport().Msaa3D = high ? Viewport.Msaa.Msaa4X : Viewport.Msaa.Msaa2X;
        }
    }
}
