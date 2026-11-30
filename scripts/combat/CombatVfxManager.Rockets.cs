using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using SkyBattle3D.Rockets;
using SkyBattle3D.Settings;
using SkyBattle3D.World;

namespace SkyBattle3D.Combat;

public partial class CombatVfxManager
{
    private sealed class RocketVisual
    {
        public required Node3D Root;
        public required MeshInstance3D Exhaust;
        public required StandardMaterial3D ExhaustMaterial;
        public Node3D? Model;
        public string? ModelHash;
        public int CatalogVersion;
        public float Tail;
        public float VisualAge;
        public float Glow;
        public bool Smoke;
        public Vector3 Mount;
    }

    private const int MaxRocketNodes = 96;
    private const float ModelDistanceSquared = 420 * 420;
    private readonly Dictionary<int, RocketVisual> _missileNodes = new();
    private readonly Stack<RocketVisual> _rocketPool = new();
    private readonly Dictionary<string, PackedScene> _rocketScenes = new();
    private readonly Dictionary<string, Task<byte[]?>> _rocketDownloads = new();
    private readonly Queue<string> _pendingRocketAssets = new();
    private readonly HashSet<int> _activeRocketIds = new();
    private readonly List<int> _retiredRocketIds = new();
    private RocketCatalog _rocketCatalog = RocketCatalog.Empty;
    private Task<RocketCatalog?>? _rocketCatalogRequest;
    private int _lastOnlineRocketVersion = -1;
    private SphereMesh? _rocketExhaustMesh;
    private MultiMeshInstance3D? _rocketFallbackBatch;

    private void PrepareRocketVisuals()
    {
        _rocketFallbackBatch = new MultiMeshInstance3D
        {
            Name = "RocketFallbackBatch",
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            MaterialOverride = _missileMat,
            Multimesh = new MultiMesh
            {
                TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
                Mesh = _missileBodyMesh,
                InstanceCount = MaxRocketNodes,
                VisibleInstanceCount = 0
            }
        };
        AddChild(_rocketFallbackBatch);
        UseRocketCatalog(RocketSources.BuiltIn);
        _rocketCatalogRequest = RocketSources.FetchCatalogAsync(null);
    }

    internal void ApplyOnlineRocketVersion(int version)
    {
        if (version == _lastOnlineRocketVersion) return;
        _lastOnlineRocketVersion = version;
        UseRocketCatalog(version > 0 ? RocketCatalog.Empty : RocketSources.BuiltIn);
        _rocketCatalogRequest = version > 0 ? RocketSources.FetchCatalogAsync(version) : null;
    }

    private void UseRocketCatalog(RocketCatalog catalog)
    {
        _rocketCatalog = catalog;
        _pendingRocketAssets.Clear();
        _rocketDownloads.Clear();
        var needed = catalog.Rockets.Where(model => model.Enabled).Select(model => model.AssetHash).ToHashSet();
        foreach (string hash in _rocketScenes.Keys.Where(hash => !needed.Contains(hash)).ToArray())
            _rocketScenes.Remove(hash);
        foreach (RocketVisual visual in _rocketPool)
        {
            if (visual.ModelHash == null || needed.Contains(visual.ModelHash)) continue;
            visual.Model?.QueueFree();
            visual.Model = null;
            visual.ModelHash = null;
        }

        foreach (RocketModel model in catalog.Rockets.Where(model => model.Enabled).DistinctBy(model => model.AssetHash))
        {
            if (_rocketScenes.ContainsKey(model.AssetHash)) continue;
            var bundled = RocketSources.BuiltIn.Rockets.FirstOrDefault(item => item.AssetHash == model.AssetHash);
            if (bundled?.BuiltInFile is { } file)
            {
                string path = $"res://assets/rockets/{file}";
                if (ResourceLoader.Exists(path) && GD.Load<PackedScene>(path) is { } scene)
                    _rocketScenes.Add(model.AssetHash, scene);
            }
            else
            {
                _pendingRocketAssets.Enqueue(model.AssetHash);
            }
        }
    }

    private void PollRocketAssets()
    {
        if (_rocketCatalogRequest is { IsCompleted: true } request)
        {
            _rocketCatalogRequest = null;
            if (request.IsCompletedSuccessfully && request.Result is { } catalog) UseRocketCatalog(catalog);
        }

        // Limit parallel downloads and GLB imports so one large catalog cannot stall a frame.
        string? ready = null;
        foreach (var (hash, download) in _rocketDownloads)
            if (download.IsCompleted) { ready = hash; break; }
        if (ready != null)
        {
            Task<byte[]?> download = _rocketDownloads[ready];
            _rocketDownloads.Remove(ready);
            if (download.IsCompletedSuccessfully && download.Result is { } bytes)
            {
                try
                {
                    using var document = new GltfDocument();
                    using var state = new GltfState();
                    if (document.AppendFromBuffer(bytes, "", state) == Error.Ok && document.GenerateScene(state) is { } node)
                    {
                        var scene = new PackedScene();
                        if (scene.Pack(node) == Error.Ok) _rocketScenes[ready] = scene;
                        node.Free();
                    }
                }
                catch (Exception error)
                {
                    GD.PushWarning($"Rocket model could not be loaded: {error.Message}");
                }
            }
        }
        while (_rocketDownloads.Count < 2 && _pendingRocketAssets.TryDequeue(out string? hash))
            _rocketDownloads.Add(hash, RocketSources.FetchAssetAsync(hash));
    }

    private void UpdateMissileVisualsAndTrails(float dt)
    {
        if (_sim == null) return;
        PollRocketAssets();
        bool high = UserSettings.GraphicsPreset == GraphicsQualityPreset.High;
        _missileSmokeTimer += dt;
        bool smokeFrame = _missileSmokeTimer >= (high ? 0.045f : 0.10f);
        if (smokeFrame) _missileSmokeTimer = 0;
        Vector3 cameraPos = GetViewport().GetCamera3D()?.GlobalPosition ?? Vector3.Zero;
        int fallbackCount = 0;
        _activeRocketIds.Clear();
        foreach (MissileInstance missile in _sim.ActiveMissiles)
        {
            if (!missile.Active || missile.Direction.LengthSquared() < 0.001f) continue;
            float distanceSq = cameraPos.DistanceSquaredTo(missile.Position);
            if (distanceSq > 2200 * 2200) continue;
            bool nearCamera = distanceSq <= ModelDistanceSquared;
            _activeRocketIds.Add(missile.Id);
            if (!_missileNodes.TryGetValue(missile.Id, out RocketVisual? visual))
            {
                if (_missileNodes.Count >= MaxRocketNodes) continue;
                visual = AcquireRocket(missile.VisualAircraftClass, nearCamera);
                _missileNodes.Add(missile.Id, visual);
            }
            else if (visual.CatalogVersion != _rocketCatalog.Version ||
                (nearCamera && visual.Model == null && _rocketCatalog.Resolve(missile.VisualAircraftClass) is { } profile &&
                 _rocketScenes.ContainsKey(profile.Model.AssetHash)))
            {
                float age = visual.VisualAge;
                ConfigureRocket(visual, missile.VisualAircraftClass, nearCamera);
                visual.VisualAge = age;
            }

            Vector3 direction = missile.Direction.Normalized();
            Vector3 up = Mathf.Abs(direction.Dot(Vector3.Up)) > 0.96f ? Vector3.Right : Vector3.Up;
            Basis basis = Basis.LookingAt(direction, up);
            Vector3 launchOffset = Vector3.Zero;
            if (missile.Age < 0.12f && visual.Mount != Vector3.Zero)
            {
                Vector3 mountUp = missile.VisualLaunchUp;
                if (mountUp.LengthSquared() < 0.5f || Mathf.Abs(direction.Dot(mountUp)) > 0.96f) mountUp = up;
                launchOffset = Basis.LookingAt(direction, mountUp) * visual.Mount * Mathf.Max(0, 1 - missile.Age / 0.12f);
            }
            visual.Root.GlobalTransform = new Transform3D(basis, missile.Position + launchOffset);
            visual.VisualAge += dt;
            bool showModel = visual.Model != null && nearCamera;
            if (visual.Model != null) visual.Model.Visible = showModel;
            if (!showModel && _rocketFallbackBatch?.Multimesh is { } fallback)
                fallback.SetInstanceTransform(fallbackCount++, new Transform3D(basis * new Basis(Vector3.Right, -Mathf.Pi / 2), missile.Position + launchOffset));
            visual.Exhaust.Scale = new Vector3(0.34f, 0.34f, 1.35f + 0.22f * Mathf.Sin(visual.VisualAge * 66f));
            visual.Exhaust.Position = new Vector3(0, 0, visual.Tail + 0.48f);
            if (smokeFrame && visual.Smoke && distanceSq < 700 * 700 && _smokePuffs.Count < (high ? 78 : 34))
                SpawnSmokePuff(visual.Root.GlobalPosition - direction * (visual.Tail + 0.45f),
                    Vector3.Up * 1.8f, 0.38f, 1.9f, 0.62f, new Color(0.8f, 0.84f, 0.91f, 0.42f));
        }
        if (_rocketFallbackBatch?.Multimesh is { } batch) batch.VisibleInstanceCount = fallbackCount;

        _retiredRocketIds.Clear();
        foreach (int id in _missileNodes.Keys)
            if (!_activeRocketIds.Contains(id)) _retiredRocketIds.Add(id);
        foreach (int id in _retiredRocketIds)
        {
            RocketVisual visual = _missileNodes[id];
            _missileNodes.Remove(id);
            ReturnRocket(visual);
        }
    }

    private RocketVisual AcquireRocket(int classId, bool nearCamera)
    {
        RocketVisual visual = _rocketPool.TryPop(out RocketVisual? pooled) ? pooled : CreateRocket();
        ConfigureRocket(visual, classId, nearCamera);
        visual.Root.Show();
        return visual;
    }

    private void ConfigureRocket(RocketVisual visual, int classId, bool nearCamera)
    {
        visual.CatalogVersion = _rocketCatalog.Version;
        var assigned = _rocketCatalog.Resolve(classId);
        float scale = assigned is { } entry ? entry.Model.Scale * entry.Weapon.Scale : 1;
        string? hash = assigned?.Model.AssetHash;
        if (hash == null || !_rocketScenes.TryGetValue(hash, out PackedScene? scene))
        {
            hash = null;
            scene = null;
        }

        if (visual.ModelHash != hash)
        {
            visual.Model?.Hide();
            visual.Model?.QueueFree();
            // Distant missiles already use the batched fallback. Build a mesh scene only when it can be seen.
            visual.Model = nearCamera ? scene?.Instantiate<Node3D>() : null;
            visual.ModelHash = visual.Model != null ? hash : null;
            if (visual.Model != null)
            {
                visual.Root.AddChild(visual.Model);
                foreach (Node node in visual.Model.FindChildren("*", nameof(MeshInstance3D), true, false))
                    ((MeshInstance3D)node).CastShadow = GeometryInstance3D.ShadowCastingSetting.Off;
            }
        }

        visual.Tail = 1.25f;
        if (visual.Model != null && assigned is { } profile)
        {
            visual.Model.Position = ToVector(profile.Model.Offset);
            visual.Model.RotationDegrees = ToVector(profile.Model.Rotation);
            visual.Model.Scale = Vector3.One * scale;
            visual.Tail = Mathf.Max(0.2f, MeasureTail(visual.Model, Transform3D.Identity));
        }
        RocketEffects? effects = assigned?.Weapon.Effects ?? assigned?.Model.Effects;
        Color color = effects == null ? new Color("FFB950") : new Color(effects.Color);
        visual.Glow = effects?.Glow ?? 1.4f;
        visual.Smoke = effects?.Smoke ?? true;
        visual.Mount = ToVector(assigned?.Weapon.Mount);
        visual.VisualAge = 0;
        visual.ExhaustMaterial.AlbedoColor = color;
        visual.ExhaustMaterial.Emission = color;
        visual.ExhaustMaterial.EmissionEnergyMultiplier = visual.Glow;
        visual.Exhaust.Visible = visual.Glow > 0;
    }

    private RocketVisual CreateRocket()
    {
        Node3D root = new() { Name = "MissileVisual" };
        _rocketExhaustMesh ??= new SphereMesh { RadialSegments = 8, Rings = 4 };
        StandardMaterial3D material = new()
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            EmissionEnabled = true
        };
        MeshInstance3D exhaust = new()
        {
            Mesh = _rocketExhaustMesh,
            MaterialOverride = material,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        };
        root.AddChild(exhaust);
        AddChild(root, forceReadableName: true);
        return new RocketVisual { Root = root, Exhaust = exhaust, ExhaustMaterial = material };
    }

    private void ResetMissileVisuals()
    {
        foreach (RocketVisual visual in _missileNodes.Values) ReturnRocket(visual);
        _missileNodes.Clear();
        if (_rocketFallbackBatch?.Multimesh is { } batch) batch.VisibleInstanceCount = 0;
    }

    private void ReturnRocket(RocketVisual visual)
    {
        visual.Root.Hide();
        _rocketPool.Push(visual);
    }

    private static Vector3 ToVector(RocketVector? value) =>
        value == null ? Vector3.Zero : new Vector3(value.X, value.Y, value.Z);

    private static float MeasureTail(Node3D node, Transform3D parent)
    {
        Transform3D relative = parent * node.Transform;
        float tail = 0;
        if (node is MeshInstance3D { Mesh: not null } mesh)
        {
            Aabb bounds = mesh.GetAabb();
            for (int corner = 0; corner < 8; corner++)
                tail = Mathf.Max(tail, (relative * bounds.GetEndpoint(corner)).Z);
        }
        foreach (Node child in node.GetChildren())
            if (child is Node3D modelNode) tail = Mathf.Max(tail, MeasureTail(modelNode, relative));
        return tail;
    }
}
