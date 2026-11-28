using System.Linq;
using Godot;
using SkyBattle3D.Flight;
using SkyBattle3D.Settings;

namespace SkyBattle3D.World;

public enum LightingMood
{
    DaylightGameplay = 0,
    GoldenSunset = 1
}

public enum GraphicsQualityPreset
{
    Performance = 0,
    High = 1
}

/// <summary>
/// Manages Daylight Gameplay (bottom-left reference) vs Golden Sunset (top-right reference) lighting
/// and Performance vs High graphics presets for M1 benchmarking.
/// Toggle lighting live with key 'L' and graphics preset with key 'P'.
/// </summary>
public partial class AtmosphereController : Node
{
    [Export] public LightingMood CurrentMood { get; set; } = LightingMood.DaylightGameplay;
    [Export] public GraphicsQualityPreset CurrentPreset { get; set; } = GraphicsQualityPreset.Performance;
    [Export] public bool PreserveSceneLighting { get; set; }

    private WorldEnvironment? _worldEnv;
    private DirectionalLight3D? _sunLight;
    private ArchipelagoWorld? _archipelago;
    private PlayerAircraft? _aircraft;

    public override void _Ready()
    {
        _worldEnv = GetNodeOrNull<WorldEnvironment>("../WorldEnvironment");
        _sunLight = GetNodeOrNull<DirectionalLight3D>("../SunLight");
        _archipelago = GetNodeOrNull<ArchipelagoWorld>("../ArchipelagoWorld");
        _aircraft = GetNodeOrNull<PlayerAircraft>("../FalconX");

        UserSettings.EnsureLoaded();
        CurrentPreset = UserSettings.GraphicsPreset;
        UserSettings.Changed += OnUserSettingsChanged;

        string[] args = OS.GetCmdlineUserArgs().Concat(OS.GetCmdlineArgs()).ToArray();
        if (args.Any(a => a == "--preset-sunset"))
        {
            CurrentMood = LightingMood.GoldenSunset;
        }
        if (args.Any(a => a == "--quality-high"))
        {
            CurrentPreset = GraphicsQualityPreset.High;
        }
        else if (args.Any(a => a == "--quality-performance"))
        {
            CurrentPreset = GraphicsQualityPreset.Performance;
        }

        if (args.Any(a => a == "--uncapped"))
        {
            DisplayServer.WindowSetVsyncMode(DisplayServer.VSyncMode.Disabled);
        }

        // Defer one frame so ArchipelagoWorld finishes building water & cloud materials
        CallDeferred(MethodName.ApplyAllSettings);
    }

    public override void _ExitTree()
    {
        UserSettings.Changed -= OnUserSettingsChanged;
    }

    private void OnUserSettingsChanged()
    {
        if (CurrentPreset != UserSettings.GraphicsPreset)
        {
            ApplyQualityPreset(UserSettings.GraphicsPreset);
        }
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event is InputEventKey keyEvent && keyEvent.Pressed && !keyEvent.Echo)
        {
            if (keyEvent.PhysicalKeycode == Key.L && !PreserveSceneLighting)
            {
                CurrentMood = CurrentMood == LightingMood.DaylightGameplay
                    ? LightingMood.GoldenSunset
                    : LightingMood.DaylightGameplay;
                ApplyMood(CurrentMood);
                NotifyHud(CurrentMood == LightingMood.GoldenSunset
                    ? "ÁNH SÁNG: HOÀNG HÔN (THAM CHIẾU Ô TRÊN PHẢI)"
                    : "ÁNH SÁNG: BAN NGÀY GAMEPLAY (CHUẨN Ô DƯỚI TRÁI)");
            }
            else if (keyEvent.PhysicalKeycode == Key.P)
            {
                CurrentPreset = CurrentPreset == GraphicsQualityPreset.Performance
                    ? GraphicsQualityPreset.High
                    : GraphicsQualityPreset.Performance;
                ApplyQualityPreset(CurrentPreset);
                UserSettings.SetGraphicsPreset(CurrentPreset, save: true);
                NotifyHud($"ĐỒ HỌA PRESET: {CurrentPreset.ToString().ToUpperInvariant()}");
            }
        }
    }

    public void ApplyAllSettings()
    {
        if (!PreserveSceneLighting) ApplyMood(CurrentMood);
        ApplyQualityPreset(CurrentPreset);
    }

    public void ApplyMood(LightingMood mood)
    {
        CurrentMood = mood;
        if (_worldEnv?.Environment == null || _sunLight == null)
        {
            return;
        }

        Environment env = _worldEnv.Environment;
        ProceduralSkyMaterial? skyMat = env.Sky?.SkyMaterial as ProceduralSkyMaterial;

        if (mood == LightingMood.DaylightGameplay)
        {
            // Warm side light keeps the flight corridor readable and models the cliff faces.
            _sunLight.RotationDegrees = new Vector3(-34.0f, -49.0f, 0.0f);
            _sunLight.LightColor = new Color(1.0f, 0.95f, 0.86f);
            _sunLight.LightEnergy = 1.36f;

            if (skyMat != null)
            {
                skyMat.SkyTopColor = new Color(0.11f, 0.34f, 0.60f);
                skyMat.SkyHorizonColor = new Color(0.58f, 0.74f, 0.86f);
                skyMat.GroundHorizonColor = new Color(0.55f, 0.70f, 0.81f);
                skyMat.GroundBottomColor = new Color(0.07f, 0.18f, 0.31f);
                skyMat.SunAngleMax = 26.0f;
                skyMat.SunCurve = 0.08f;
            }

            env.AmbientLightColor = new Color(0.63f, 0.72f, 0.84f);
            env.AmbientLightSkyContribution = 0.48f;
            env.FogLightColor = new Color(0.57f, 0.69f, 0.80f);
            env.FogDensity = 0.000065f;
            env.FogSkyAffect = 0.12f;

            if (_archipelago?.WaterMaterial is ShaderMaterial water)
            {
                water.SetShaderParameter("deep_water_color", new Color(0.06f, 0.19f, 0.31f, 1.0f));
                water.SetShaderParameter("mid_water_color", new Color(0.10f, 0.36f, 0.48f, 1.0f));
                water.SetShaderParameter("shallow_water_color", new Color(0.19f, 0.64f, 0.66f, 1.0f));
                water.SetShaderParameter("sandbar_color", new Color(0.45f, 0.76f, 0.71f, 1.0f));
                water.SetShaderParameter("mist_color", env.FogLightColor);
            }

            if (_archipelago?.CloudMaterial is ShaderMaterial cloud)
            {
                Vector3 sunDir = _sunLight.GlobalBasis.Z.Normalized();
                cloud.SetShaderParameter("sun_direction", sunDir);
                cloud.SetShaderParameter("lit_color", new Color(1.0f, 0.97f, 0.91f, 0.95f));
                cloud.SetShaderParameter("shadow_color", new Color(0.53f, 0.63f, 0.73f, 0.90f));
                cloud.SetShaderParameter("rim_color", new Color(1.0f, 0.95f, 0.87f, 1.0f));
                cloud.SetShaderParameter("horizon_fog_color", new Vector3(env.FogLightColor.R, env.FogLightColor.G, env.FogLightColor.B));
            }
        }
        else
        {
            // Golden-amber sunset facing the archipelago horizon (Top-Right Reference)
            // Note: DirectionalLight3D shines along -Basis.Z, so Basis.Z points toward the sun in the sky!
            // Putting sun low ahead-left (-Z, -X, +Y) -> RotationDegrees(-14, 158, 0) places sun right above the distant islands!
            _sunLight.RotationDegrees = new Vector3(-14.5f, 158.0f, 0.0f);
            _sunLight.LightColor = new Color(1.0f, 0.64f, 0.34f);
            _sunLight.LightEnergy = 1.55f;

            if (skyMat != null)
            {
                skyMat.SkyTopColor = new Color(0.20f, 0.24f, 0.52f);
                skyMat.SkyHorizonColor = new Color(0.98f, 0.60f, 0.35f);
                skyMat.GroundHorizonColor = new Color(0.86f, 0.48f, 0.32f);
                skyMat.GroundBottomColor = new Color(0.08f, 0.14f, 0.28f);
                skyMat.SunAngleMax = 38.0f;
                skyMat.SunCurve = 0.11f;
            }

            env.AmbientLightColor = new Color(0.76f, 0.56f, 0.54f);
            env.AmbientLightSkyContribution = 0.62f;
            env.FogLightColor = new Color(0.94f, 0.62f, 0.42f);
            env.FogDensity = 0.000115f;
            env.FogSkyAffect = 0.24f;

            if (_archipelago?.WaterMaterial is ShaderMaterial water)
            {
                water.SetShaderParameter("deep_water_color", new Color(0.05f, 0.19f, 0.36f, 1.0f));
                water.SetShaderParameter("mid_water_color", new Color(0.09f, 0.36f, 0.54f, 1.0f));
                water.SetShaderParameter("shallow_water_color", new Color(0.14f, 0.68f, 0.72f, 1.0f));
                water.SetShaderParameter("sandbar_color", new Color(0.42f, 0.82f, 0.76f, 1.0f));
                water.SetShaderParameter("mist_color", new Color(0.82f, 0.61f, 0.53f));
            }

            if (_archipelago?.CloudMaterial is ShaderMaterial cloud)
            {
                Vector3 sunDir = _sunLight.GlobalBasis.Z.Normalized();
                cloud.SetShaderParameter("sun_direction", sunDir);
                cloud.SetShaderParameter("lit_color", new Color(1.0f, 0.82f, 0.60f, 0.95f));
                cloud.SetShaderParameter("shadow_color", new Color(0.46f, 0.36f, 0.56f, 0.94f));
                cloud.SetShaderParameter("rim_color", new Color(1.0f, 0.68f, 0.32f, 1.0f));
                cloud.SetShaderParameter("horizon_fog_color", new Vector3(0.94f, 0.62f, 0.42f));
            }
        }
    }

    public void ApplyQualityPreset(GraphicsQualityPreset preset)
    {
        CurrentPreset = preset;
        Viewport? vp = GetViewport();
        if (vp == null)
        {
            return;
        }

        _archipelago?.WaterMaterial?.SetShaderParameter("coastal_detail", preset == GraphicsQualityPreset.High ? 1.0f : 0.0f);

        bool high = preset == GraphicsQualityPreset.High;
        vp.Scaling3DScale = SkyBattle3D.Mobile.MobilePlatform.IsPlaytest ? 0.72f : 1.0f;
        vp.AnisotropicFilteringLevel = high ? Viewport.AnisotropicFiltering.Anisotropy8X : Viewport.AnisotropicFiltering.Anisotropy4X;
        vp.ScreenSpaceAA = !high && RenderingServer.GetCurrentRenderingMethod() == "forward_plus"
            ? Viewport.ScreenSpaceAAEnum.Smaa : Viewport.ScreenSpaceAAEnum.Disabled;

        if (!high)
        {
            // Tuned for rock-solid >= 60 FPS at 1920x1080 on MacBook Air M1 16 GB
            vp.Msaa3D = Viewport.Msaa.Disabled;
            if (_sunLight != null)
            {
                _sunLight.ShadowEnabled = !SkyBattle3D.Mobile.MobilePlatform.IsPlaytest;
                _sunLight.DirectionalShadowMode = DirectionalLight3D.ShadowMode.Orthogonal;
                _sunLight.DirectionalShadowMaxDistance = 380.0f;
            }
            if (_worldEnv?.Environment != null)
            {
                _worldEnv.Environment.GlowEnabled = true;
                _worldEnv.Environment.GlowIntensity = 0.32f;
            }
            if (_archipelago?.CoastalTreesMultiMesh != null)
            {
                _archipelago.CoastalTreesMultiMesh.VisibilityRangeEnd = 1350.0f;
                _archipelago.CoastalTreesMultiMesh.CastShadow = GeometryInstance3D.ShadowCastingSetting.Off;
            }
        }
        else
        {
            // High preset: sharper shadows, 2x MSAA, extended foliage draw distance
            vp.Msaa3D = UserSettings.SelectedAircraft is AircraftClassId.VelyxApex or AircraftClassId.KittyNeon
                ? Viewport.Msaa.Msaa4X : Viewport.Msaa.Msaa2X;
            if (_sunLight != null)
            {
                _sunLight.ShadowEnabled = !SkyBattle3D.Mobile.MobilePlatform.IsPlaytest;
                _sunLight.DirectionalShadowMode = DirectionalLight3D.ShadowMode.Parallel4Splits;
                _sunLight.DirectionalShadowMaxDistance = 900.0f;
            }
            if (_worldEnv?.Environment != null)
            {
                _worldEnv.Environment.GlowEnabled = true;
                _worldEnv.Environment.GlowIntensity = 0.40f;
            }
            if (_archipelago?.CoastalTreesMultiMesh != null)
            {
                _archipelago.CoastalTreesMultiMesh.VisibilityRangeEnd = 2200.0f;
                _archipelago.CoastalTreesMultiMesh.CastShadow = GeometryInstance3D.ShadowCastingSetting.On;
            }
        }
    }

    private void NotifyHud(string text)
    {
        _aircraft?.ShowStatusMessage(text);
        GD.Print($"[ATMOSPHERE] {text}");
    }
}
