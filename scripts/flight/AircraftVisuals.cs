using Godot;
using SkyBattle3D.Combat;
using System.Collections.Generic;

namespace SkyBattle3D.Flight;

/// <summary>
/// Presentation-only wrapper node for the aircraft 3D mesh and twin-engine thruster visuals.
/// Keeps the temporary SkyBattle_Raven_X9.glb untouched on disk while tuning runtime material
/// contrast and driving twin exhaust plumes + wake particles at both nozzles.
/// </summary>
public partial class AircraftVisuals : Node3D
{
    [ExportGroup("Model Overrides")]
    [Export] public Vector3 ModelRotationDegrees { get; set; } = Vector3.Zero;
    [Export] public Vector3 ModelScale { get; set; } = Vector3.One;
    [Export] public bool EnhanceSilhouetteContrast { get; set; } = true;
    [Export(PropertyHint.Range, "0.0,20.0,0.5")] public float VisualBankLagDegrees { get; set; } = 8.5f;
    [Export(PropertyHint.Range, "0.0,12.0,0.5")] public float VisualPitchLagDegrees { get; set; } = 4.5f;

    private Node3D? _modelPivot;
    private Node3D? _thrusterLeft;
    private Node3D? _thrusterRight;
    private GpuParticles3D? _trailLeft;
    private GpuParticles3D? _trailRight;
    private ParticleProcessMaterial? _trailProcessMat;
    private ShaderMaterial? _trailShaderMat;
    private OmniLight3D? _engineGlowLight;
    private StandardMaterial3D? _outerPlumeMaterial;
    private StandardMaterial3D? _innerCoreMaterial;
    private Node3D? _customClassModelRoot;
    private Vector3 _smoothedVisualAngles;
    private Vector3 _defaultLeftNozzle;
    private Vector3 _defaultRightNozzle;
    private Vector3 _defaultEngineGlow;
    private Vector3 _leftWakeOffset;
    private Vector3 _rightWakeOffset;
    private ApexAircraftEffects? _apexEffects;
    private TitanclawEffects? _titanclawEffects;
    private HeavyEngineEffects? _heavyEngines;
    public void ApplyHeavyTuning(HeavyAircraftTuning? tuning)
    {
        if (tuning != null) _heavyEngines?.SetTuning(tuning);
    }
    public TitanclawReactorSnapshot TitanclawReactor { get; set; }
    public float HullIntegrity { get; set; } = 1f;
    private readonly List<Node3D> _extraEngines = new();
    public bool AbilityActive { get; set; }

    public bool UseHangarMaterials { get; set; }
    // Mobile hangar keeps the desktop material treatment while loading the flight mesh.
    public bool PreferFlightModel { get; set; }
    public AircraftClassId CurrentClassId { get; private set; } = AircraftClassId.FalconX;

    public int LoadedMeshCount { get; private set; }
    public Aabb LocalVisualBounds { get; private set; }
    internal Vector3 ToModelPivotGlobal(Vector3 localPosition) => (_modelPivot ?? this).ToGlobal(localPosition);

    public override void _Ready()
    {
        _modelPivot = GetNodeOrNull<Node3D>("ModelPivot") ?? this;
        _thrusterLeft = GetNodeOrNull<Node3D>("ModelPivot/ThrusterLeft");
        _thrusterRight = GetNodeOrNull<Node3D>("ModelPivot/ThrusterRight");
        _trailLeft = GetNodeOrNull<GpuParticles3D>("ModelPivot/TrailParticlesLeft");
        _trailRight = GetNodeOrNull<GpuParticles3D>("ModelPivot/TrailParticlesRight");
        _engineGlowLight = GetNodeOrNull<OmniLight3D>("ModelPivot/EngineGlowLight");
        _defaultLeftNozzle = _thrusterLeft?.Position ?? Vector3.Zero;
        _defaultRightNozzle = _thrusterRight?.Position ?? Vector3.Zero;
        _defaultEngineGlow = _engineGlowLight?.Position ?? Vector3.Zero;
        _leftWakeOffset = (_trailLeft?.Position ?? _defaultLeftNozzle) - _defaultLeftNozzle;
        _rightWakeOffset = (_trailRight?.Position ?? _defaultRightNozzle) - _defaultRightNozzle;

        ApplyModelOverrides();
        if (EnhanceSilhouetteContrast)
        {
            Node? ravenRoot = GetNodeOrNull("ModelPivot/RavenX9Model");
            if (ravenRoot != null)
            {
                ApplyRuntimeMaterialContrast(ravenRoot, UseHangarMaterials);
            }
        }

        SetupThrusterMaterials();
        SetupWakeParticles();
        SetAircraftClass(CurrentClassId);
    }

    public void SetAircraftClass(AircraftClassId classId)
    {
        _apexEffects = null;
        if (_heavyEngines != null)
        {
            _heavyEngines.Hide();
            _heavyEngines.QueueFree();
            _heavyEngines = null;
        }
        if (_titanclawEffects != null)
        {
            _titanclawEffects.Hide();
            _titanclawEffects.QueueFree();
            _titanclawEffects = null;
        }
        TitanclawReactor = default;
        HullIntegrity = 1f;
        foreach (Node3D engine in _extraEngines)
        {
            engine.Hide();
            engine.QueueFree();
        }
        _extraEngines.Clear();
        CurrentClassId = classId;
        Node3D pivot = _modelPivot ?? GetNodeOrNull<Node3D>("ModelPivot") ?? this;
        Node3D? ravenRoot = pivot.GetNodeOrNull<Node3D>("RavenX9Model");

        if (_customClassModelRoot != null && IsInstanceValid(_customClassModelRoot))
        {
            _customClassModelRoot.Hide();
            _customClassModelRoot.QueueFree();
            _customClassModelRoot = null;
        }

        Node3D? importedModel = null;
        AircraftClassSpec spec = AircraftCatalog.Get(classId);
        if ((UseHangarMaterials && !PreferFlightModel ? spec.HangarModelPath ?? spec.ImportedModelPath : spec.ImportedModelPath) is string modelPath)
        {
            importedModel = ResourceLoader.Load<PackedScene>(modelPath)?.Instantiate<Node3D>();
            if (importedModel != null)
            {
                importedModel.Scale *= spec.ImportedModelScale;
                _customClassModelRoot = importedModel;
            }
            else
            {
                GD.PushError($"Could not load aircraft model {modelPath}.");
            }
        }
        else if (classId != AircraftClassId.FalconX)
        {
            _customClassModelRoot = AircraftSilhouetteBuilder.BuildCustomModelRoot(classId, UseHangarMaterials);
        }

        if (ravenRoot != null) ravenRoot.Visible = _customClassModelRoot == null;
        if (_customClassModelRoot != null) pivot.AddChild(_customClassModelRoot);
        bool flagship = classId == AircraftClassId.Titanclaw;
        if (_thrusterLeft != null) _thrusterLeft.Visible = !flagship;
        if (_thrusterRight != null) _thrusterRight.Visible = !flagship;
        if (_trailLeft != null) _trailLeft.Emitting = !flagship;
        if (_trailRight != null) _trailRight.Emitting = !flagship;
        if (_engineGlowLight != null) _engineGlowLight.Visible = !flagship;
        if (flagship && importedModel != null && DisplayServer.GetName() != "headless")
        {
            _titanclawEffects = new TitanclawEffects { Name = "TitanclawEffects" };
            pivot.AddChild(_titanclawEffects);
            _titanclawEffects.Configure(importedModel, UseHangarMaterials);
        }
        PlaceEngineEffects(pivot, importedModel);
        if (spec.TrainingLaser?.Heavy is { } tuning && importedModel != null && DisplayServer.GetName() != "headless")
        {
            bool overlord = classId == AircraftClassId.RavagerReaperOverlord;
            _heavyEngines = new HeavyEngineEffects { Name = "HeavyEngineEffects" };
            pivot.AddChild(_heavyEngines);
            if (overlord) _heavyEngines.Scale = Vector3.One * 0.42f;
            _heavyEngines.Configure(importedModel, tuning, overlord ? spec.AccentColor : null);
            if (_thrusterLeft != null) _thrusterLeft.Hide();
            if (_thrusterRight != null) _thrusterRight.Hide();
        }
        if (classId == AircraftClassId.Colossus)
        {
            if (_thrusterLeft != null) _thrusterLeft.Hide();
            if (_thrusterRight != null) _thrusterRight.Hide();
            if (_trailLeft != null) _trailLeft.Emitting = false;
            if (_trailRight != null) _trailRight.Emitting = false;
            if (_engineGlowLight != null) _engineGlowLight.Hide();
        }
        if ((classId == AircraftClassId.VelyxApex || classId == AircraftClassId.KittyNeon) && importedModel != null)
        {
            _apexEffects = new ApexAircraftEffects { Name = "ApexEnergyEffects" };
            importedModel.AddChild(_apexEffects);
            _apexEffects.Configure(importedModel, UseHangarMaterials, classId == AircraftClassId.KittyNeon);
        }
        if (SkyBattle3D.Mobile.MobilePlatform.IsPlaytest)
            AircraftMeshLighting.EnsureNormals(GetActiveMeshRoot()!);
        MeasureVisualHierarchy();
    }

    private void PlaceEngineEffects(Node3D pivot, Node3D? importedModel)
    {
        Node3D? leftMount = (importedModel?.FindChild("EngineMount_L", owned: false)
            ?? importedModel?.FindChild("EngineMount_L0", owned: false)
            ?? importedModel?.FindChild("EngineMount_L_0", owned: false)) as Node3D;
        Node3D? rightMount = (importedModel?.FindChild("EngineMount_R", owned: false)
            ?? importedModel?.FindChild("EngineMount_R0", owned: false)
            ?? importedModel?.FindChild("EngineMount_R_0", owned: false)) as Node3D;
        Vector3 left = leftMount != null ? pivot.ToLocal(leftMount.GlobalPosition) : _defaultLeftNozzle;
        Vector3 right = rightMount != null ? pivot.ToLocal(rightMount.GlobalPosition) : _defaultRightNozzle;

        if (_thrusterLeft != null) _thrusterLeft.Position = left;
        if (_thrusterRight != null) _thrusterRight.Position = right;
        if (_trailLeft != null) _trailLeft.Position = left + _leftWakeOffset;
        if (_trailRight != null) _trailRight.Position = right + _rightWakeOffset;
        if (CurrentClassId == AircraftClassId.KittyNeon && importedModel != null)
        {
            AddExtraEngine(pivot, importedModel, "EngineMount_L_1", _thrusterLeft, _trailLeft);
            AddExtraEngine(pivot, importedModel, "EngineMount_R_1", _thrusterRight, _trailRight);
        }
        if (_engineGlowLight != null)
        {
            Vector3 nozzleShift = ((left + right) - (_defaultLeftNozzle + _defaultRightNozzle)) * 0.5f;
            _engineGlowLight.Position = _defaultEngineGlow + nozzleShift;
        }
    }

    private void AddExtraEngine(Node3D pivot, Node3D model, string anchorName, Node3D? plume, GpuParticles3D? trail)
    {
        if (model.FindChild(anchorName, owned: false) is not Node3D anchor || plume == null) return;
        Node3D extra = (Node3D)plume.Duplicate();
        extra.Name = anchorName + "_Plasma";
        pivot.AddChild(extra);
        extra.Position = pivot.ToLocal(anchor.GlobalPosition);
        _extraEngines.Add(extra);
        if (trail != null)
        {
            var wake = (GpuParticles3D)trail.Duplicate();
            wake.Name = anchorName + "_Wake";
            pivot.AddChild(wake);
            wake.Position = extra.Position + _leftWakeOffset;
            _extraEngines.Add(wake);
        }
    }

    public Node? GetActiveMeshRoot()
    {
        if (CurrentClassId != AircraftClassId.FalconX && _customClassModelRoot != null && IsInstanceValid(_customClassModelRoot))
        {
            return _customClassModelRoot;
        }
        return GetNodeOrNull("ModelPivot/RavenX9Model") ?? (Node?)_modelPivot ?? this;
    }

    public void ApplyModelOverrides()
    {
        Node3D? ravenRoot = GetNodeOrNull<Node3D>("ModelPivot/RavenX9Model");
        if (ravenRoot != null)
        {
            ravenRoot.RotationDegrees = ModelRotationDegrees;
            ravenRoot.Scale = ModelScale;
        }
    }

    public void UpdateVisualState(
        float throttle,
        bool isBoosting,
        float normalizedRollRate,
        float normalizedPitchRate,
        float dt)
    {
        if (_modelPivot != null && _modelPivot != this)
        {
            Vector3 targetAngles = new(
                normalizedPitchRate * VisualPitchLagDegrees,
                0.0f,
                -normalizedRollRate * VisualBankLagDegrees);
            float blend = 1.0f - Mathf.Exp(-10.0f * Mathf.Max(dt, 0.001f));
            _smoothedVisualAngles = _smoothedVisualAngles.Lerp(targetAngles, blend);
            _modelPivot.RotationDegrees = _smoothedVisualAngles;
        }

        _heavyEngines?.Step(throttle, isBoosting, dt, UseHangarMaterials);
        if (CurrentClassId == AircraftClassId.Titanclaw)
        {
            _titanclawEffects?.Update(throttle, isBoosting, TitanclawReactor, HullIntegrity, dt, UseHangarMaterials);
            return;
        }

        _apexEffects?.SetEnergyState(isBoosting, AbilityActive);
        bool kitty = CurrentClassId == AircraftClassId.KittyNeon;
        bool apex = CurrentClassId == AircraftClassId.VelyxApex;
        float thrustFactor = isBoosting ? 2.15f : Mathf.Lerp(0.55f, 1.12f, throttle);
        Vector3 plumeScale = new(
            isBoosting ? 1.28f : 0.94f,
            isBoosting ? 1.28f : 0.94f,
            thrustFactor * (apex && isBoosting ? 2.1f : kitty && isBoosting ? 1.35f : 1.0f));

        if (_thrusterLeft != null)
        {
            _thrusterLeft.Scale = plumeScale;
        }

        if (_thrusterRight != null)
        {
            _thrusterRight.Scale = plumeScale;
        }

        foreach (Node3D engine in _extraEngines)
            if (engine is not GpuParticles3D) engine.Scale = plumeScale;

        if (_outerPlumeMaterial != null)
        {
            Color outerColor = isBoosting
                ? new Color(1.0f, 0.36f, 0.72f, 0.78f)
                : new Color(1.0f, 0.42f, 0.12f, 0.58f);
            if (apex) outerColor = new Color(0.52f, 0.10f, 1.0f, 0.72f);
            if (kitty) outerColor = new Color(1.0f, 0.12f, 0.64f, 0.58f);
            _outerPlumeMaterial.AlbedoColor = outerColor;
            _outerPlumeMaterial.Emission = new Color(outerColor.R, outerColor.G, outerColor.B);
            _outerPlumeMaterial.EmissionEnergyMultiplier = isBoosting ? 4.4f : 2.2f;
        }

        if (_innerCoreMaterial != null)
        {
            Color coreColor = isBoosting
                ? new Color(1.0f, 0.94f, 0.70f, 0.96f)
                : new Color(1.0f, 0.78f, 0.30f, 0.90f);
            if (apex) coreColor = new Color(0.68f, 0.65f, 1.0f, 0.96f);
            if (kitty) coreColor = new Color(1.0f, 0.68f, 0.92f, 0.85f);
            _innerCoreMaterial.AlbedoColor = coreColor;
            _innerCoreMaterial.Emission = new Color(coreColor.R, coreColor.G, coreColor.B);
            _innerCoreMaterial.EmissionEnergyMultiplier = isBoosting ? 6.2f : 3.2f;
        }

        if (_trailProcessMat != null)
        {
            float baseVel = isBoosting ? 26.0f : Mathf.Lerp(7.0f, 14.0f, throttle);
            _trailProcessMat.InitialVelocityMin = baseVel * 0.85f;
            _trailProcessMat.InitialVelocityMax = baseVel * 1.15f;
            _trailProcessMat.ScaleMin = isBoosting ? 0.55f : 0.30f;
            _trailProcessMat.ScaleMax = isBoosting ? 0.92f : 0.52f;
        }

        if (_trailShaderMat != null)
        {
            Color wakeTint = isBoosting
                ? new Color(1.0f, 0.48f, 0.76f, 0.78f)
                : new Color(1.0f, 0.52f, 0.20f, 0.46f);
            if (apex) wakeTint = new Color(0.42f, 0.25f, 1.0f, 0.65f);
            if (kitty) wakeTint = new Color(1.0f, 0.18f, 0.72f, 0.5f);
            _trailShaderMat.SetShaderParameter("tint_color", wakeTint);
            _trailShaderMat.SetShaderParameter("energy_multiplier", isBoosting ? 3.8f : 1.9f);
        }

        if (_trailLeft != null)
        {
            _trailLeft.Lifetime = isBoosting ? 0.26 : 0.16;
        }

        if (_trailRight != null)
        {
            _trailRight.Lifetime = isBoosting ? 0.26 : 0.16;
        }

        if (_engineGlowLight != null)
        {
            _engineGlowLight.LightEnergy = isBoosting ? 0.95f : Mathf.Lerp(0.22f, 0.45f, throttle);
            _engineGlowLight.LightColor = kitty ? new Color(1.0f, 0.12f, 0.55f) : isBoosting
                ? new Color(1.0f, 0.52f, 0.34f)
                : new Color(1.0f, 0.45f, 0.16f);
        }
    }

    private static void ApplyRuntimeMaterialContrast(Node node, bool inHangar)
    {
        if (node is MeshInstance3D meshInst && meshInst.Mesh != null)
        {
            string name = meshInst.Name.ToString();
            int surfCount = meshInst.Mesh.GetSurfaceCount();
            for (int s = 0; s < surfCount; s++)
            {
                if (meshInst.GetActiveMaterial(s) is not StandardMaterial3D srcMat)
                {
                    continue;
                }

                StandardMaterial3D tuned = (StandardMaterial3D)srcMat.Duplicate();
                if (name.Contains("Accent") || name.Contains("Stripe") || name.Contains("Mark") || name.Contains("Chevron"))
                {
                    // Vibrant orange tactical trim so silhouette reads clearly over blue sea & clouds
                    tuned.AlbedoColor = new Color(0.96f, 0.42f, 0.10f, 1.0f);
                    tuned.Metallic = 0.25f;
                    tuned.Roughness = 0.34f;
                    tuned.EmissionEnabled = true;
                    tuned.Emission = new Color(0.95f, 0.36f, 0.06f);
                    tuned.EmissionEnergyMultiplier = 0.32f;
                }
                else if (name.Contains("WingLight") || name.Contains("ShoulderLight"))
                {
                    tuned.AlbedoColor = new Color(0.30f, 0.88f, 1.0f, 1.0f);
                    tuned.EmissionEnabled = true;
                    tuned.Emission = new Color(0.18f, 0.82f, 1.0f);
                    tuned.EmissionEnergyMultiplier = 2.4f;
                }
                else if (name.Contains("EngineCore"))
                {
                    tuned.AlbedoColor = new Color(1.0f, 0.78f, 0.34f, 1.0f);
                    tuned.EmissionEnabled = true;
                    tuned.Emission = new Color(1.0f, 0.52f, 0.12f);
                    tuned.EmissionEnergyMultiplier = 3.8f;
                }
                else if (name.Contains("CanopyGlass"))
                {
                    tuned.AlbedoColor = new Color(0.06f, 0.14f, 0.22f, 1.0f);
                    tuned.Metallic = 0.78f;
                    tuned.Roughness = inHangar ? 0.17f : 0.10f;
                    if (inHangar)
                    {
                        tuned.AlbedoColor = new Color(0.12f, 0.23f, 0.32f);
                    }
                }
                else if (!name.Contains("Navigation"))
                {
                    // Dark gunmetal stealth chassis for strong contrast against bright sky & turquoise water
                    Color c = tuned.AlbedoColor;
                    tuned.AlbedoColor = inHangar
                        ? new Color(c.R * 0.92f + 0.037f, c.G * 0.97f + 0.044f, c.B * 1.02f + 0.055f)
                        : new Color(c.R * 0.58f, c.G * 0.60f, c.B * 0.66f, 1.0f);
                    tuned.Metallic = Mathf.Clamp(tuned.Metallic + 0.18f, 0.35f, inHangar ? 0.60f : 0.78f);
                    tuned.Roughness = Mathf.Clamp(tuned.Roughness - 0.08f, 0.24f, 0.50f);
                }

                meshInst.SetSurfaceOverrideMaterial(s, tuned);
            }
        }

        foreach (Node child in node.GetChildren())
        {
            ApplyRuntimeMaterialContrast(child, inHangar);
        }
    }

    private void SetupThrusterMaterials()
    {
        _outerPlumeMaterial = new StandardMaterial3D
        {
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            BlendMode = BaseMaterial3D.BlendModeEnum.Add,
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
            AlbedoColor = new Color(1.0f, 0.42f, 0.12f, 0.58f),
            EmissionEnabled = true,
            Emission = new Color(1.0f, 0.42f, 0.12f),
            EmissionEnergyMultiplier = 2.2f
        };

        _innerCoreMaterial = new StandardMaterial3D
        {
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            BlendMode = BaseMaterial3D.BlendModeEnum.Add,
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
            AlbedoColor = new Color(1.0f, 0.78f, 0.30f, 0.90f),
            EmissionEnabled = true,
            Emission = new Color(1.0f, 0.78f, 0.30f),
            EmissionEnergyMultiplier = 3.2f
        };

        AssignPlumeMaterial("ModelPivot/ThrusterLeft/OuterPlume", _outerPlumeMaterial);
        AssignPlumeMaterial("ModelPivot/ThrusterRight/OuterPlume", _outerPlumeMaterial);
        AssignPlumeMaterial("ModelPivot/ThrusterLeft/InnerCore", _innerCoreMaterial);
        AssignPlumeMaterial("ModelPivot/ThrusterRight/InnerCore", _innerCoreMaterial);
    }

    private void SetupWakeParticles()
    {
        Shader? particleShader = GD.Load<Shader>("res://shaders/ThrusterParticle.gdshader");
        if (particleShader == null)
        {
            return;
        }

        _trailShaderMat = new ShaderMaterial
        {
            Shader = particleShader
        };
        _trailShaderMat.SetShaderParameter("tint_color", new Color(1.0f, 0.52f, 0.20f, 0.46f));
        _trailShaderMat.SetShaderParameter("energy_multiplier", 1.9f);

        Gradient colorRamp = new();
        colorRamp.Offsets = new float[] { 0.0f, 0.35f, 1.0f };
        colorRamp.Colors = new Color[]
        {
            new(1.0f, 0.92f, 0.70f, 0.95f),
            new(1.0f, 0.48f, 0.24f, 0.65f),
            new(0.55f, 0.22f, 0.68f, 0.0f)
        };
        GradientTexture1D rampTex = new() { Gradient = colorRamp };

        Curve scaleCurve = new();
        scaleCurve.AddPoint(new Vector2(0.0f, 0.85f));
        scaleCurve.AddPoint(new Vector2(0.4f, 1.15f));
        scaleCurve.AddPoint(new Vector2(1.0f, 0.25f));
        CurveTexture scaleTex = new() { Curve = scaleCurve };

        _trailProcessMat = new ParticleProcessMaterial
        {
            Direction = new Vector3(0.0f, 0.0f, 1.0f),
            Spread = 4.5f,
            Gravity = Vector3.Zero,
            InitialVelocityMin = 9.0f,
            InitialVelocityMax = 13.0f,
            ScaleMin = 0.32f,
            ScaleMax = 0.52f,
            ScaleCurve = scaleTex,
            ColorRamp = rampTex
        };

        QuadMesh quad = new()
        {
            Size = new Vector2(0.75f, 0.75f),
            Material = _trailShaderMat
        };

        ConfigureEmitter(_trailLeft, _trailProcessMat, quad);
        ConfigureEmitter(_trailRight, _trailProcessMat, quad);
    }

    private static void ConfigureEmitter(GpuParticles3D? emitter, ParticleProcessMaterial procMat, QuadMesh drawPass)
    {
        if (emitter == null)
        {
            return;
        }

        emitter.Amount = 36;
        emitter.Lifetime = 0.18;
        emitter.LocalCoords = true;
        emitter.FixedFps = 60;
        emitter.CastShadow = GeometryInstance3D.ShadowCastingSetting.Off;
        emitter.ProcessMaterial = procMat;
        emitter.DrawPass1 = drawPass;
        emitter.Emitting = true;
    }

    private void AssignPlumeMaterial(string path, Material mat)
    {
        MeshInstance3D? mesh = GetNodeOrNull<MeshInstance3D>(path);
        if (mesh != null)
        {
            mesh.MaterialOverride = mat;
        }
    }

    public void MeasureVisualHierarchy()
    {
        Node? modelRoot = GetActiveMeshRoot();
        LoadedMeshCount = 0;
        bool hasBounds = false;
        Aabb combined = new();

        AccumulateBounds(modelRoot!, Transform3D.Identity, ref combined, ref hasBounds);
        LocalVisualBounds = hasBounds ? combined : new Aabb();
    }

    private void AccumulateBounds(Node node, Transform3D parentTransform, ref Aabb combined, ref bool hasBounds)
    {
        if (node is ApexAircraftEffects) return;
        Transform3D currentTransform = parentTransform;
        if (node is Node3D node3D && node != _modelPivot && node != this)
        {
            currentTransform = parentTransform * node3D.Transform;
        }

        if (node is MeshInstance3D meshInstance && meshInstance.Mesh != null)
        {
            LoadedMeshCount++;
            Aabb meshAabb = currentTransform * meshInstance.Mesh.GetAabb();
            combined = hasBounds ? combined.Merge(meshAabb) : meshAabb;
            hasBounds = true;
        }

        foreach (Node child in node.GetChildren())
        {
            AccumulateBounds(child, currentTransform, ref combined, ref hasBounds);
        }
    }
}
