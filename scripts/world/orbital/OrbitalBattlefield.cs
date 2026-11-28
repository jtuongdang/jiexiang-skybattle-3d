using Godot;

namespace SkyBattle3D.World;

/// <summary>Composes the independently authored GLB landmarks and their static collision geometry.</summary>
public partial class OrbitalBattlefield : Node3D
{
    private const string ModelDirectory = "res://assets/world/orbital/";
    [Export] public bool CollisionOnly { get; set; }

    public override void _Ready()
    {
        bool render = !CollisionOnly && DisplayServer.GetName() != "headless";
        ShaderMaterial? basalt = render ? CreateMaterial("OrbitalRock", "stone_tint", new Color("6b7484"), 0.10f) : null;
        ShaderMaterial? iron = render ? CreateMaterial("OrbitalRock", "stone_tint", new Color("8a7368"), 0.19f) : null;
        AddLandmark("BrokenStation", "broken_station", OrbitalBattlefieldLayout.Station, 0f, render, null);
        AddLandmark("BasaltSpireWest", "basalt_spire_a", OrbitalBattlefieldLayout.CentralPass + new Vector3(42, 20, -277), 0.22f, render, basalt);
        AddLandmark("BasaltSpireEast", "basalt_spire_b", OrbitalBattlefieldLayout.CentralPass + new Vector3(130, -12, 228), -0.14f, render, basalt);
        AddLandmark("AmberArch", "amber_arch", OrbitalBattlefieldLayout.AmberPass + new Vector3(105, -63, 0), -0.10f, render, iron);
        AddDebris(render);
    }

    private void AddLandmark(string name, string model, Vector3 position, float yaw, bool render, ShaderMaterial? rockMaterial)
    {
        Node3D asset = LoadModel(model);
        var body = new StaticBody3D
        {
            Name = name, Position = position, Rotation = new Vector3(0f, yaw, 0f), CollisionLayer = 1, CollisionMask = 0
        };
        AddChild(body);

        foreach (Node child in asset.GetChildren())
        {
            if (child is not MeshInstance3D { Mesh: { } mesh } part) continue;
            if (part.Name.ToString().StartsWith("Solid", System.StringComparison.Ordinal))
            {
                body.AddChild(new CollisionShape3D { Shape = mesh.CreateTrimeshShape(), Transform = part.Transform });
                if (rockMaterial != null) part.MaterialOverride = rockMaterial;
            }
        }

        if (render)
        {
            if (model == "broken_station") ApplyStationMaterials(asset);
            body.AddChild(asset);
        }
        else asset.Free();
    }

    private static void ApplyStationMaterials(Node3D station)
    {
        var armour = CreateMaterial("OrbitalStation", "metal_tint", new Color("667689"), 0.47f);
        var frame = CreateMaterial("OrbitalStation", "metal_tint", new Color("3c495a"), 0.58f);
        foreach (Node child in station.GetChildren())
        {
            if (child is not MeshInstance3D { Mesh: { } mesh } part) continue;
            for (int i = 0; i < mesh.GetSurfaceCount(); i++)
            {
                switch (mesh.SurfaceGetMaterial(i)?.ResourceName)
                {
                    case "Armour" or "Trim": part.SetSurfaceOverrideMaterial(i, armour); break;
                    case "Frame" or "Panel": part.SetSurfaceOverrideMaterial(i, frame); break;
                }
            }
        }
    }

    private void AddDebris(bool render)
    {
        if (!render) return;
        var rng = new RandomNumberGenerator { Seed = 93 };
        for (int variant = 0; variant < 3; variant++)
        {
            Node3D asset = LoadModel($"debris_{variant + 1}");
            Mesh mesh = asset.GetNode<MeshInstance3D>("SolidRock").Mesh;
            var debris = new MultiMesh
            {
                TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
                Mesh = mesh, InstanceCount = 51
            };
            for (int i = 0; i < debris.InstanceCount; i++)
            {
                float x = rng.RandfRange(-1550, 1500);
                bool below = i % 2 == 0;
                float y = below ? rng.RandfRange(-325, -123) : rng.RandfRange(625, 1250);
                float z = rng.RandfRange(-1730, 1780);
                float size = rng.RandfRange(1.8f, 11f);
                Basis rotation = Basis.FromEuler(new Vector3(rng.Randf(), rng.Randf() * Mathf.Tau, rng.Randf()));
                var origin = new Vector3(x, y, z);
                debris.SetInstanceTransform(i, new Transform3D(rotation.Scaled(new Vector3(size, size * 0.8f, size)), origin));
            }
            AddChild(new MultiMeshInstance3D
            {
                Name = $"BeltDebris_{variant + 1}", Multimesh = debris,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            });
            asset.Free();
        }
    }

    private static Node3D LoadModel(string model) =>
        GD.Load<PackedScene>($"{ModelDirectory}{model}.glb").Instantiate<Node3D>();

    private static ShaderMaterial CreateMaterial(string shader, string parameter, Color tint, float metal)
    {
        var material = new ShaderMaterial { Shader = GD.Load<Shader>($"res://shaders/{shader}.gdshader") };
        material.SetShaderParameter(parameter, tint);
        material.SetShaderParameter("metal_amount", metal);
        return material;
    }
}
