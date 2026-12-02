using Godot;
using SkyBattle3D.Settings;
using SkyBattle3D.World;

namespace SkyBattle3D.Hangar;

/// <summary>Dedicated EX display bay with a generated HDR studio panorama and local reflections.</summary>
public partial class ApexShowcase : Node3D
{
    private WorldEnvironment? _world;
    private Godot.Environment? _original;
    private Godot.Environment? _cinematic;
    private ReflectionProbe? _probe;
    private Node3D? _oldGeometry;
    private float _time;
    private StandardMaterial3D? _archMaterial;
    private StandardMaterial3D? _deckMaterial;
    private readonly System.Collections.Generic.List<Light3D> _studioLights = new();

    public void Configure(WorldEnvironment world, Node3D oldGeometry)
    {
        _world = world;
        GetViewport().GetCamera3D()?.SetCullMaskValue(20, false);
        _original = world.Environment;
        _oldGeometry = oldGeometry;
        foreach (Node child in GetParent().GetChildren())
            if (child is Light3D light) _studioLights.Add(light);
        Image panorama = Image.CreateEmpty(512, 256, false, Image.Format.Rgbf);
        for (int y = 0; y < 256; y++)
        for (int x = 0; x < 512; x++)
        {
            float u = x / 512.0f;
            float v = y / 256.0f;
            float key = Mathf.Exp(-Mathf.Pow((u - 0.24f) / 0.06f, 8) - Mathf.Pow((v - 0.36f) / 0.13f, 8));
            float rim = Mathf.Exp(-Mathf.Pow((u - 0.72f) / 0.035f, 8) - Mathf.Pow((v - 0.5f) / 0.23f, 8));
            float blue = Mathf.Exp(-Mathf.Pow((u - 0.48f) / 0.025f, 8) - Mathf.Pow((v - 0.42f) / 0.2f, 8));
            panorama.SetPixel(x, y, new Color(0.025f + key * 2.8f + rim * 2,
                0.035f + key * 3.0f + rim * 0.3f + blue * 1.5f,
                0.07f + key * 3.3f + rim * 3.5f + blue * 3));
        }
        _cinematic = new Godot.Environment
        {
            BackgroundMode = Godot.Environment.BGMode.Color,
            BackgroundColor = new Color(0.008f, 0.012f, 0.025f),
            Sky = new Sky { SkyMaterial = new PanoramaSkyMaterial { Panorama = ImageTexture.CreateFromImage(panorama) } },
            AmbientLightSource = Godot.Environment.AmbientSource.Sky,
            AmbientLightEnergy = 0.95f,
            ReflectedLightSource = Godot.Environment.ReflectionSource.Sky,
            TonemapMode = Godot.Environment.ToneMapper.Aces,
            GlowEnabled = true,
            GlowBlendMode = Godot.Environment.GlowBlendModeEnum.Screen,
            GlowIntensity = 0.4f,
            GlowHdrThreshold = 0.7f,
            GlowBloom = 0.035f,
            SsaoEnabled = true, SsaoRadius = 0.45f, SsaoIntensity = 1.2f
        };
        var floor = new StandardMaterial3D
        {
            AlbedoColor = new Color(0.032f, 0.044f, 0.075f), Metallic = 0.90f, Roughness = 0.17f
        };
        AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(28, 0.15f, 26), Material = floor }, Position = new Vector3(0, -0.2f, -2) });
        AddBackdropGrid();
        _archMaterial = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            EmissionEnabled = true,
            EmissionEnergyMultiplier = 3.1f
        };
        _deckMaterial = (StandardMaterial3D)_archMaterial.Duplicate();
        _deckMaterial.EmissionEnergyMultiplier = 2.4f;
        var amberTrim = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            AlbedoColor = new Color(1.0f, 0.68f, 0.24f),
            EmissionEnabled = true,
            Emission = new Color(1.0f, 0.62f, 0.18f),
            EmissionEnergyMultiplier = 2.6f
        };
        for (int i = 0; i < 5; i++)
        {
            var arch = new MeshInstance3D
            {
                Mesh = new TorusMesh { InnerRadius = 6.55f, OuterRadius = 6.67f, Rings = 72, RingSegments = 8, Material = _archMaterial },
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                Position = new Vector3(-0.9f, 2.55f, -4.8f - i * 2.1f),
                RotationDegrees = new Vector3(90, 0, 0)
            };
            AddChild(arch);
        }
        // Subtle warm-amber vertical wall accent strips behind the cyan portal rings (matching reference)
        foreach (float side in new[] { -8.6f, 6.8f })
        {
            AddChild(new MeshInstance3D
            {
                Position = new Vector3(side, 3.6f, -9.5f),
                Mesh = new BoxMesh { Size = new Vector3(0.09f, 6.4f, 0.12f), Material = amberTrim },
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            });
        }
        var softbox = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            AlbedoColor = new Color(0.8f, 0.87f, 1), EmissionEnabled = true,
            Emission = new Color(0.8f, 0.87f, 1), EmissionEnergyMultiplier = 3.0f
        };
        AddChild(new MeshInstance3D
        {
            Layers = 1u << 19,
            Position = new Vector3(-3, 5.5f, 1),
            Mesh = new BoxMesh { Size = new Vector3(4.5f, 0.12f, 3.0f), Material = softbox }
        });
        AddChild(new MeshInstance3D
        {
            Layers = 1u << 19,
            Position = new Vector3(5, 3.0f, -2),
            Mesh = new BoxMesh { Size = new Vector3(0.12f, 4.5f, 4.0f), Material = softbox }
        });
        _probe = new ReflectionProbe
        {
            Position = new Vector3(0, 2, 0), Size = new Vector3(24, 14, 24),
            Interior = false, Intensity = 0.8f, UpdateMode = ReflectionProbe.UpdateModeEnum.Once,
            MaxDistance = 30, BoxProjection = true, CullMask = 1u | (1u << 19)
        };
        AddChild(_probe);
        for (int i = 0; i < 2; i++)
        {
            var light = new OmniLight3D
            {
                Name = "ApexRim" + i, Position = new Vector3(i == 0 ? -5 : 5, 3.0f, -3),
                LightColor = i == 0 ? new Color(0.42f, 0.08f, 1) : new Color(0.08f, 0.38f, 1),
                LightEnergy = 1.6f, OmniRange = 14, ShadowEnabled = false
            };
            AddChild(light);
        }
        AddChild(new OmniLight3D
        {
            Name = "ShowcaseFrontFill",
            Position = new Vector3(-0.8f, 3.5f, 7),
            LightColor = new Color(0.32f, 0.61f, 1.0f),
            LightEnergy = 3.2f,
            OmniRange = 16,
            OmniAttenuation = 0.6f
        });
        var keyLight = new SpotLight3D
        {
            Position = new Vector3(-2, 7, 5), LightColor = new Color(0.72f, 0.82f, 1),
            LightEnergy = 2.6f, SpotRange = 22, SpotAngle = 55, ShadowEnabled = true
        };
        AddChild(new DirectionalLight3D
        {
            RotationDegrees = new Vector3(-48, -25, 0),
            LightColor = new Color(0.68f, 0.78f, 1.0f), LightEnergy = 1.0f,
            ShadowEnabled = true, DirectionalShadowMaxDistance = 30
        });
        AddChild(keyLight);
        keyLight.LookAt(new Vector3(0, 0.9f, 0), Vector3.Up);
        Vector3 stageCenter = new(-1.10f, 0.0f, -0.45f);
        var platform = new MeshInstance3D
        {
            Position = stageCenter + new Vector3(0, 0.05f, 0),
            Mesh = new CylinderMesh { TopRadius = 5.45f, BottomRadius = 5.75f, Height = 0.28f,
                RadialSegments = 96, Material = floor }
        };
        AddChild(platform);

        // Concentric glowing violet-purple turntable rings + warm amber perimeter segments (matching Hangar reference)
        foreach (float ringR in new[] { 4.35f, 5.18f, 5.62f })
        {
            AddChild(new MeshInstance3D
            {
                Position = stageCenter + new Vector3(0, 0.20f, 0),
                Mesh = new TorusMesh { InnerRadius = ringR - 0.035f, OuterRadius = ringR + 0.035f, Rings = 72, RingSegments = 8, Material = _deckMaterial },
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            });
        }
        for (int i = 0; i < 10; i++)
        {
            float angle = (Mathf.Tau / 10f) * i + 0.18f;
            var seg = new MeshInstance3D
            {
                Position = stageCenter + new Vector3(Mathf.Cos(angle) * 4.82f, 0.205f, Mathf.Sin(angle) * 4.82f),
                Rotation = new Vector3(0f, -angle, 0f),
                Mesh = new BoxMesh { Size = new Vector3(0.14f, 0.04f, 0.92f), Material = amberTrim },
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            };
            AddChild(seg);
        }
        SetActive(false);
    }

    private void AddBackdropGrid()
    {
        const float back = -16.0f;
        StandardMaterial3D material = new()
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            AlbedoColor = new Color("263455")
        };
        ImmediateMesh grid = new();
        grid.SurfaceBegin(Mesh.PrimitiveType.Lines, material);
        for (int x = -15; x <= 15; x++)
        {
            grid.SurfaceAddVertex(new Vector3(x, 0, back));
            grid.SurfaceAddVertex(new Vector3(x, 13, back));
        }
        for (int y = 0; y <= 13; y++)
        {
            grid.SurfaceAddVertex(new Vector3(-15, y, back));
            grid.SurfaceAddVertex(new Vector3(15, y, back));
        }
        grid.SurfaceEnd();
        AddChild(new MeshInstance3D
        {
            Name = "ShowcaseBackdropGrid",
            Mesh = grid,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        });
    }

    public void SetActive(bool active, bool pink = false)
    {
        Visible = active;
        if (_archMaterial != null)
        {
            _archMaterial.AlbedoColor = _archMaterial.Emission = pink
                ? new Color(1.0f, 0.12f, 0.48f)
                : new Color(0.07f, 0.53f, 1.0f);
        }
        if (_deckMaterial != null)
        {
            _deckMaterial.AlbedoColor = _deckMaterial.Emission = pink
                ? new Color(1.0f, 0.08f, 0.52f)
                : new Color(0.53f, 0.16f, 1.0f);
        }
        for (int i = 0; i < 2; i++)
        {
            var rim = GetNode<OmniLight3D>("ApexRim" + i);
            rim.LightColor = pink ? new Color(1, 0.18f + i * 0.3f, 0.65f)
                : i == 0 ? new Color(0.42f, 0.08f, 1) : new Color(0.08f, 0.38f, 1);
        }
        foreach (Light3D light in _studioLights) light.Visible = !active;
        if (_oldGeometry != null) _oldGeometry.Visible = !active;
        if (_world != null) _world.Environment = active ? _cinematic : _original;
        if (_probe != null) _probe.Visible = active;
        if (_cinematic != null)
        {
            bool high = UserSettings.GraphicsPreset == GraphicsQualityPreset.High;
            _cinematic.SsaoEnabled = high;
            _cinematic.GlowIntensity = high ? 0.47f : 0.38f;
        }
        if (active) GetViewport().Msaa3D = UserSettings.GraphicsPreset == GraphicsQualityPreset.High
            ? Viewport.Msaa.Msaa4X : Viewport.Msaa.Msaa2X;
    }

    public override void _Process(double delta)
    {
        if (!Visible) return;
        _time += (float)delta;
        var rim = GetNode<OmniLight3D>("ApexRim0");
        rim.Position = new Vector3(-5 + Mathf.Sin(_time * 0.25f), 3.0f, -3);
    }
}
