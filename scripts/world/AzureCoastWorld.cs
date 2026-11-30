using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using SkyBattle3D.Settings;
using static SkyBattle3D.World.AzureCoastTerrain;

namespace SkyBattle3D.World;

internal enum AzureCoastDeparture
{
    Lighthouse,
    SnowCanyon,
    Offshore,
    Badlands,
    Volcanic
}

/// <summary>Offline Azure Coast renderer. Physics coverage never changes with the visual LOD.</summary>
public partial class AzureCoastWorld : Node3D
{
    [Export] public Material? TerrainMaterial { get; set; }
    [Export] public ShaderMaterial? OceanMaterial { get; set; }

    internal const string PackPath = "res://assets/world/azure_coast/terrain.bin";
    internal const string OffshorePackPath = "res://assets/world/azure_coast/offshore.bin";
    internal const string SouthwestPackPath = "res://assets/world/azure_coast/southwest.bin";
    private static readonly Rect2I OffshoreTiles = new(5, 7, 3, 2);
    private static readonly Rect2I SouthwestTiles = new(0, 2, 4, 7);
    internal const string PropPath = "res://assets/world/azure_coast/coast_props.glb";
    private static readonly Basis RawToWorld = new(Vector3.Right, -Mathf.Pi / 2);
    internal static readonly Vector3 LighthouseApproach = new(20900, 3100, 40500);
    internal static readonly Vector3 Lighthouse = new(23000, 2173, 39000);
    internal static readonly Vector3 Harbor = new(13600, 1000, -22200);
    internal static readonly Vector3 SnowPeak = new(15250, 13591, -48620);

    private static readonly Vector3 SnowCanyonEntrance = new(7000, 8419, -49600);
    private static readonly Vector3 SnowCanyonExit = new(5181, 8606, -48550);

    internal static readonly Vector3 OffshoreApproach = new(35500, 650, 65200);
    private static readonly Vector3 BadlandsApproach = new(-39300, 3320, 11700);
    private static readonly Vector3 VolcanoApproach = new(-43000, 2550, 54900);

    internal static Transform3D FreeFlightSpawn(AzureCoastDeparture departure) => departure switch
    {
        AzureCoastDeparture.Offshore => new Transform3D(Basis.LookingAt(Vector3.Back), OffshoreApproach),
        AzureCoastDeparture.Badlands => new Transform3D(Basis.LookingAt(new Vector3(-0.54f, -0.09f, -0.84f)), BadlandsApproach),
        AzureCoastDeparture.Volcanic => new Transform3D(Basis.LookingAt(new Vector3(-0.11f, -0.06f, 1f)), VolcanoApproach),
        AzureCoastDeparture.SnowCanyon => new Transform3D(Basis.LookingAt(SnowCanyonExit - SnowCanyonEntrance), SnowCanyonEntrance),
        _ => new Transform3D(Basis.LookingAt(new Vector3(
            Lighthouse.X - LighthouseApproach.X, 0, Lighthouse.Z - LighthouseApproach.Z)), LighthouseApproach)
    };

    private readonly CancellationTokenSource _lifetime = new();
    private readonly List<TileVisual> _tiles = new(TileCount + OffshoreTiles.Size.X + SouthwestTiles.Size.X);
    private readonly Dictionary<Vector2I, int> _tileIds = new();
    private readonly HashSet<int> _detailed = new();
    private readonly Dictionary<int, Mesh> _meshes = new();
    private Node3D? _target;
    private Task<Surface>? _pendingSurface;
    private int _pendingTile;
    private double _updateRemaining;
    private int _previousMaxFps;
    private Viewport? _viewport;
    private DirectionalLight3D? _sun;
    private Godot.Environment? _environment;
    private float _baseFogDensity;
    private float _previousRenderScale;
    private Viewport.Msaa _previousMsaa;

    public bool IsWorldReady { get; private set; }
    public override void _Ready()
    {
        if (TerrainMaterial is not { } terrainMaterial)
        {
            GD.PushError("Azure Coast terrain material is missing.");
            SetProcess(false);
            return;
        }

        byte[] basePack = FileAccess.GetFileAsBytes(PackPath);
        byte[] offshorePack = FileAccess.GetFileAsBytes(OffshorePackPath);
        byte[] southwestPack = FileAccess.GetFileAsBytes(SouthwestPackPath);
        if (!TryReadPropTables(basePack, TileCount, "AC01"u8, out var propTables) ||
            !TryReadPropTables(offshorePack, OffshoreTiles.Area, "ACO1"u8, out var offshoreProps) ||
            !TryReadPropTables(southwestPack, SouthwestTiles.Area, "ACS1"u8, out var southwestProps))
        {
            GD.PushError("Azure Coast terrain pack is missing or invalid.");
            SetProcess(false);
            return;
        }

        if (!LoadPropMeshes())
        {
            GD.PushError("Azure Coast prop library is missing or incomplete.");
            SetProcess(false);
            return;
        }

        bool headless = DisplayServer.GetName() == "headless";
        if (!headless)
        {
            _previousMaxFps = Engine.MaxFps;
            Engine.MaxFps = _previousMaxFps <= 0 ? 60 : Math.Min(_previousMaxFps, 60);
            _viewport = GetViewport();
            _sun = GetNodeOrNull<DirectionalLight3D>("../SunLight");
            if (GetNodeOrNull<WorldEnvironment>("../WorldEnvironment") is { Environment: { } sky } worldEnvironment)
            {
                _environment = (Godot.Environment)sky.Duplicate();
                _baseFogDensity = _environment.FogDensity;
                worldEnvironment.Environment = _environment;
            }
            _previousRenderScale = _viewport.Scaling3DScale;
            _previousMsaa = _viewport.Msaa3D;
            UserSettings.Changed += ApplyGraphicsPreset;
            ApplyGraphicsPreset();
        }
        _target = GetNodeOrNull<Node3D>("../FalconX");
        for (int i = 0; i < TileCount; i++)
        {
            Vector2I cell = TileCell(i);
            if (OffshoreTiles.HasPoint(cell) || SouthwestTiles.HasPoint(cell))
                continue;
            AddTile(cell, basePack, i, propTables[i], terrainMaterial, headless);
        }
        AddRegion(OffshoreTiles, offshorePack, offshoreProps, terrainMaterial, headless);
        AddRegion(SouthwestTiles, southwestPack, southwestProps, terrainMaterial, headless);
        if (!headless)
            ConfigureWater(offshorePack, southwestPack);

        if (!headless)
            for (int i = 97; i <= 100; i++)
                AddChild(new MeshInstance3D
                {
                    Mesh = _meshes[i], Transform = new Transform3D(RawToWorld.Scaled(Vector3.One * 1000), Vector3.Zero),
                    CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
                });

        IsWorldReady = true;
    }

    private void AddRegion(Rect2I region, byte[] pack, ArraySegment<byte>[] props, Material material, bool headless)
    {
        for (int i = 0; i < props.Length; i++)
        {
            Vector2I cell = region.Position + new Vector2I(i % region.Size.X, i / region.Size.X);
            AddTile(cell, pack, i, props[i], material, headless);
        }
    }

    private void AddTile(Vector2I cell, byte[] pack, int packIndex, ArraySegment<byte> props,
        Material material, bool headless)
    {
        var container = new Node3D { Name = $"CoastTile_{cell.X}_{cell.Y}", Position = TileOrigin(cell) };
        AddChild(container);
        var overview = new MeshInstance3D { CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
        if (!headless)
            overview.Mesh = BuildSurface(pack, packIndex, stride: 8).Upload(material);
        container.AddChild(overview);
        BuildGroundCollision(container, pack, packIndex);
        var tile = new TileVisual(container, overview, props, pack, packIndex);
        _tileIds.Add(cell, _tiles.Count);
        _tiles.Add(tile);
        AddProps(tile, detail: false, headless);
    }

    private void ConfigureWater(byte[] offshorePack, byte[] southwestPack)
    {
        if (OceanMaterial == null || GetNodeOrNull<MeshInstance3D>("../Ocean") is not { } ocean)
            return;

        var material = (ShaderMaterial)OceanMaterial.Duplicate();
        SetWaterRegion(material, "offshore", OffshoreTiles, offshorePack);
        SetWaterRegion(material, "southwest", SouthwestTiles, southwestPack);
        ocean.MaterialOverride = material;
    }

    private static void SetWaterRegion(ShaderMaterial material, string name, Rect2I region, byte[] pack)
    {
        const int quads = SampleCount - 1;
        int width = region.Size.X * quads + 1;
        int height = region.Size.Y * quads + 1;
        var depths = new byte[width * height];
        for (int z = 0; z < height; z++)
        {
            int row = Math.Min(z / quads, region.Size.Y - 1);
            for (int x = 0; x < width; x++)
            {
                int column = Math.Min(x / quads, region.Size.X - 1);
                float elevation = HeightAtSample(pack, row * region.Size.X + column,
                    x - column * quads, z - row * quads);
                depths[z * width + x] = (byte)Mathf.Clamp(Mathf.RoundToInt(-elevation / 240 * 255), 0, 255);
            }
        }
        material.SetShaderParameter(name + "_depth", ImageTexture.CreateFromImage(
            Image.CreateFromData(width, height, false, Image.Format.R8, depths)));
        Vector3 origin = TileOrigin(region.Position);
        var size = new Vector2(region.Size.X * TileSize, region.Size.Y * TileSize);
        material.SetShaderParameter(name + "_center", new Vector2(origin.X, origin.Z) + size * 0.5f);
        material.SetShaderParameter(name + "_size", size);
    }

    private void ApplyGraphicsPreset()
    {
        if (_viewport == null) return;
        bool high = UserSettings.GraphicsPreset == GraphicsQualityPreset.High;
        _viewport.Scaling3DScale = high ? 1f : .75f;
        _viewport.Msaa3D = high ? Viewport.Msaa.Msaa2X : Viewport.Msaa.Disabled;
        if (_sun != null) _sun.ShadowEnabled = high;
    }

    public override void _ExitTree()
    {
        _lifetime.Cancel();
        _lifetime.Dispose();
        if (_viewport != null)
        {
            UserSettings.Changed -= ApplyGraphicsPreset;
            _viewport.Scaling3DScale = _previousRenderScale;
            _viewport.Msaa3D = _previousMsaa;
            Engine.MaxFps = _previousMaxFps;
        }
    }

    public override void _Process(double delta)
    {
        if (!IsWorldReady || _target == null) return;
        _updateRemaining -= delta;
        if (_updateRemaining > 0) return;
        _updateRemaining = 0.12;

        Vector3 position = _target.GlobalPosition;
        if (_environment != null)
        {
            // Keep the western cliffs and volcanic silhouette readable from the adjoining sea lanes.
            float southwest = (1f - Mathf.SmoothStep(-21500f, -6500f, position.X))
                * Mathf.SmoothStep(-27000f, -12000f, position.Z);
            _environment.FogDensity = _baseFogDensity * Mathf.Lerp(1f, 0.42f, southwest);
        }

        Vector2I center = CellAt(position);
        var desired = new List<int>(9);
        for (int z = center.Y - 1; z <= center.Y + 1; z++)
            for (int x = center.X - 1; x <= center.X + 1; x++)
                if (_tileIds.TryGetValue(new Vector2I(x, z), out int id))
                    desired.Add(id);

        foreach (int id in _detailed.ToArray())
        {
            if (desired.Contains(id)) continue;
            var tile = _tiles[id];
            tile.Detail!.QueueFree();
            tile.Detail = null;
            tile.Overview.Show();
            _detailed.Remove(id);
        }

        if (_pendingSurface is { IsCompleted: false }) return;
        if (_pendingSurface != null)
        {
            if (_pendingSurface.IsCompletedSuccessfully && desired.Contains(_pendingTile))
                ShowDetail(_pendingTile, _pendingSurface.Result);
            else if (_pendingSurface.IsFaulted)
            {
                GD.PushError($"Azure Coast detail build failed: {_pendingSurface.Exception}");
                SetProcess(false);
                return;
            }
            _pendingSurface = null;
        }

        int next = desired.Where(id => !_detailed.Contains(id)).OrderBy(id =>
            (_tiles[id].Root.Position + new Vector3(TileSize / 2f, 0, TileSize / 2f) - position).LengthSquared()).FirstOrDefault(-1);
        if (next < 0) return;
        _pendingTile = next;
        TileVisual source = _tiles[next];
        CancellationToken cancellation = _lifetime.Token;
        _pendingSurface = Task.Run(() => BuildSurface(source.Pack, source.PackIndex, stride: 1, cancellation), cancellation);
    }

    private void ShowDetail(int id, Surface surface)
    {
        TileVisual tile = _tiles[id];
        tile.Detail = new Node3D { Name = "NearDetail" };
        tile.Root.AddChild(tile.Detail);
        tile.Detail.AddChild(new MeshInstance3D
        {
            Mesh = surface.Upload(TerrainMaterial!), CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        });
        AddProps(tile, detail: true, headless: false);
        tile.Overview.Hide();
        _detailed.Add(id);
    }

    private static void BuildGroundCollision(Node3D container, byte[] pack, int tile)
    {
        float[] heights = new float[SampleCount * SampleCount];
        for (int z = 0; z < SampleCount; z++)
            for (int x = 0; x < SampleCount; x++)
                heights[z * SampleCount + x] = HeightAtSample(pack, tile, x, z) / SampleSpacing;
        var body = new StaticBody3D { Name = "Ground", CollisionLayer = 1, CollisionMask = 0 };
        container.AddChild(body);
        body.AddChild(new CollisionShape3D
        {
            Shape = new HeightMapShape3D { MapWidth = SampleCount, MapDepth = SampleCount, MapData = heights },
            Position = new Vector3(TileSize / 2f, 0, TileSize / 2f),
            Scale = Vector3.One * SampleSpacing
        });
    }

    private bool LoadPropMeshes()
    {
        var library = GD.Load<PackedScene>(PropPath);
        if (library == null) return false;

        var scene = library.Instantiate();
        foreach (Node node in scene.GetChildren())
        {
            if (node is not MeshInstance3D model ||
                !int.TryParse(model.Name.ToString().Split('_')[^1], out int id))
                continue;
            // GLTF preserves the vertex data. Its shared imported material may have the color flag off.
            if (id is >= 84 and <= 96)
                for (int surface = 0; surface < model.Mesh.GetSurfaceCount(); surface++)
                    if (model.Mesh.SurfaceGetMaterial(surface) is StandardMaterial3D material)
                    {
                        material.VertexColorUseAsAlbedo = true;
                        material.VertexColorIsSrgb = true;
                    }
            _meshes.Add(id, model.Mesh);
        }
        scene.Free();

        // Keep every tree position, with a lightweight pine shared by the forests.
        _meshes.Add(0, BuildPineMesh());
        return Enumerable.Range(84, 17).All(_meshes.ContainsKey);
    }

    private static ArrayMesh BuildPineMesh()
    {
        using var surface = new SurfaceTool();
        surface.Begin(Mesh.PrimitiveType.Triangles);
        AddPineTier(surface, 0.08f, 0, 0.53f, new Color("45362b"));
        AddPineTier(surface, 0.36f, 0.28f, 0.76f, new Color("284d36"));
        AddPineTier(surface, 0.27f, 0.52f, 1f, new Color("345d40"));
        surface.GenerateNormals();
        var mesh = surface.Commit();
        mesh.SurfaceSetMaterial(0, new StandardMaterial3D
        {
            VertexColorUseAsAlbedo = true, VertexColorIsSrgb = true, Roughness = 0.9f,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled
        });
        return mesh;
    }

    private static void AddPineTier(SurfaceTool surface, float radius, float bottom, float top, Color color)
    {
        for (int i = 0; i < 6; i++)
        {
            float a = i * Mathf.Tau / 6, b = (i + 1) * Mathf.Tau / 6;
            surface.SetColor(color);
            surface.AddVertex(new Vector3(Mathf.Cos(a) * radius, Mathf.Sin(a) * radius, bottom));
            surface.AddVertex(new Vector3(0, 0, top));
            surface.AddVertex(new Vector3(Mathf.Cos(b) * radius, Mathf.Sin(b) * radius, bottom));
        }
    }

    private static bool TryReadPropTables(byte[] pack, int tileCount, ReadOnlySpan<byte> header,
        out ArraySegment<byte>[] tables)
    {
        tables = new ArraySegment<byte>[tileCount];
        int offset = HeaderBytes + tileCount * TileBytes;
        if (pack.Length < offset || !pack.AsSpan(0, HeaderBytes).SequenceEqual(header))
            return false;

        for (int tile = 0; tile < tileCount; tile++)
        {
            if (pack.Length - offset < 4) return false;
            uint count = BinaryPrimitives.ReadUInt32LittleEndian(pack.AsSpan(offset, 4));
            offset += 4;
            if (count > (pack.Length - offset) / PropBytes) return false;
            int bytes = (int)count * PropBytes;
            for (int p = offset; p < offset + bytes; p += PropBytes)
                if (pack[p] != 0 && pack[p] is < 84 or > 96)
                    return false;
            tables[tile] = new ArraySegment<byte>(pack, offset, bytes);
            offset += bytes;
        }
        return offset == pack.Length;
    }

    private void AddProps(TileVisual tile, bool detail, bool headless)
    {
        var batches = new Dictionary<int, List<Transform3D>>();
        StaticBody3D? structures = null;
        var records = tile.Props.AsSpan();
        for (int offset = 0; offset < records.Length; offset += PropBytes)
        {
            var data = records.Slice(offset, PropBytes);
            int id = data[0];
            bool landmark = id is 93 or 94 or 95 or 96;
            if (detail == landmark) continue;
            Vector3 position = new Vector3(ReadFloat(data, 1), ReadFloat(data, 5), ReadFloat(data, 9)) - tile.Root.Position;
            var size = new Vector3(ReadFloat(data, 13), ReadFloat(data, 17), ReadFloat(data, 21));
            Basis raw = new Basis(Vector3.Back, ReadFloat(data, 25));
            var transform = new Transform3D(RawToWorld * raw.ScaledLocal(size), position);
            Mesh mesh = _meshes[id];
            if (id is 93 or 94 or 95)
            {
                if (structures == null)
                {
                    structures = new StaticBody3D { Name = "Structures", CollisionLayer = 1, CollisionMask = 0 };
                    tile.Root.AddChild(structures);
                }
                var bounds = mesh.GetAabb();
                structures.AddChild(new CollisionShape3D
                {
                    Transform = new Transform3D(RawToWorld * raw, transform * bounds.GetCenter()),
                    Shape = new BoxShape3D { Size = bounds.Size * size }
                });
            }
            if (headless) continue;
            if (!batches.TryGetValue(id, out var instances)) batches.Add(id, instances = new());
            instances.Add(transform);
        }

        Node3D parent = detail ? tile.Detail! : tile.Root;
        foreach (var (id, instances) in batches)
        {
            var batch = new MultiMesh
            {
                TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
                Mesh = _meshes[id], InstanceCount = instances.Count
            };
            for (int i = 0; i < instances.Count; i++) batch.SetInstanceTransform(i, instances[i]);
            parent.AddChild(new MultiMeshInstance3D
            {
                Multimesh = batch, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            });
        }
    }

    private static float ReadFloat(ReadOnlySpan<byte> data, int offset) =>
        BinaryPrimitives.ReadSingleLittleEndian(data[offset..]);

    private sealed class TileVisual(Node3D root, MeshInstance3D overview, ArraySegment<byte> props, byte[] pack, int packIndex)
    {
        public Node3D Root { get; } = root;
        public MeshInstance3D Overview { get; } = overview;
        public ArraySegment<byte> Props { get; } = props;
        public byte[] Pack { get; } = pack;
        public int PackIndex { get; } = packIndex;
        public Node3D? Detail { get; set; }
    }
}
