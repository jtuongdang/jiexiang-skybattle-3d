using System.Collections.Generic;
using Godot;
using SkyBattle3D.Domination;

namespace SkyBattle3D.World;

/// <summary>Builds the in-game Archipelago Frontier environment and atmosphere.</summary>
public partial class ArchipelagoWorld : Node3D
{
    public ShaderMaterial? WaterMaterial { get; private set; }
    public ShaderMaterial? CloudMaterial { get; private set; }
    public MultiMeshInstance3D? CoastalTreesMultiMesh { get; private set; }

    private MultiMesh? _volcanoSmoke;
    private float _smokeTime;

    public override void _Ready()
    {
        bool render = DisplayServer.GetName() != "headless";
        Shader? terrain = render ? GD.Load<Shader>("res://shaders/CoastalTerrain.gdshader") : null;
        ArchipelagoTerrain.Build(this, terrain);
        ArchipelagoTerrain.BuildRunwayStructures(this, render);
        BuildInstancedCoastalTrees(render);
        if (!render)
        {
            SetProcess(false);
            return;
        }

        SetupOceanShader();
        BuildRunwayLighting();
        BuildLayeredCloudDecks();
        BuildVolcanoEffects();
    }

    public override void _Process(double delta)
    {
        if (_volcanoSmoke == null)
        {
            return;
        }

        _smokeTime = Mathf.PosMod(_smokeTime + (float)delta, 32);
        for (int i = 0; i < _volcanoSmoke.InstanceCount; i++)
        {
            float age = Mathf.PosMod(_smokeTime / 32 + i / (float)_volcanoSmoke.InstanceCount, 1);
            float drift = age * age;
            float size = 38 + age * 158;
            Vector3 position = ArchipelagoTerrain.Vent + new Vector3(355 * drift, 21 + 205 * age, 97 * drift);
            position.X += Mathf.Sin(i * 2.4f) * (4 + 31 * age);
            position.Z += Mathf.Cos(i * 3.8f) * (4 + 44 * age);
            Basis basis = Basis.FromScale(new Vector3(size, size * 0.72f, size));
            _volcanoSmoke.SetInstanceTransform(i, new Transform3D(basis, position));
            _volcanoSmoke.SetInstanceCustomData(i, new Color(i * 0.071f, age, 0, 0));
        }
    }

    private void SetupOceanShader()
    {
        Shader shader = GD.Load<Shader>("res://shaders/ArchipelagoWater.gdshader");
        MeshInstance3D ocean = GetNode<MeshInstance3D>("../Ocean/DeepSeaMesh");
        WaterMaterial = new ShaderMaterial { Shader = shader };

        Godot.Collections.Array<Vector4> reefs = new()
        {
            new(0, DominationSimulation.ZoneACenter.Z, 137, 345),
            new(0, DominationSimulation.ZoneCCenter.Z, 150, 345),
            new(ArchipelagoTerrain.VolcanoCenter.X, ArchipelagoTerrain.VolcanoCenter.Z, 680, 930)
        };
        foreach (ArchipelagoTerrain.Island island in ArchipelagoTerrain.Islands)
        {
            if (island.Reef > 0)
            {
                reefs.Add(new Vector4(island.Center.X, island.Center.Z, island.Foot, island.Reef));
            }
        }

        Vector3 runwayCenter = ArchipelagoTerrain.RunwayCenter;
        WaterMaterial.SetShaderParameter("runway_coast", new Vector4(runwayCenter.X, runwayCenter.Z, 116, 316));
        WaterMaterial.SetShaderParameter("reef_count", reefs.Count);
        WaterMaterial.SetShaderParameter("reef_zones", reefs);
        Godot.Collections.Array<Vector4> airfieldReefs = new();
        foreach (LaunchAirfields.Site site in LaunchAirfields.Sites)
        {
            airfieldReefs.Add(new Vector4(site.Center.X, site.Center.Z, site.Basis.Z.X, site.Basis.Z.Z));
        }
        WaterMaterial.SetShaderParameter("airfield_reefs", airfieldReefs);
        ocean.Position = new Vector3(0, 0, -1600);
        ocean.Mesh = new PlaneMesh { Size = new Vector2(18000, 18000), SubdivideWidth = 96, SubdivideDepth = 96 };
        ocean.MaterialOverride = WaterMaterial;
    }

    private void BuildRunwayLighting()
    {
        Shader runwayShader = GD.Load<Shader>("res://shaders/RunwaySurface.gdshader");
        ShaderMaterial runwayMaterial = new() { Shader = runwayShader };
        Vector3 center = ArchipelagoTerrain.RunwayCenter;
        runwayMaterial.SetShaderParameter("runway_center", new Vector2(center.X, center.Z));
        GetNode<MeshInstance3D>("../RunwayBaseIsland/RunwayDeckMesh").MaterialOverride = runwayMaterial;
        StandardMaterial3D amber = new()
        {
            AlbedoColor = new Color("#ffe0a1"), Emission = new Color("#ffc46f"), EmissionEnabled = true,
            EmissionEnergyMultiplier = 1.25f
        };
        StandardMaterial3D green = new()
        {
            AlbedoColor = new Color("#b9fbd4"), Emission = new Color("#77fac8"), EmissionEnabled = true,
            EmissionEnergyMultiplier = 1.35f
        };

        List<Vector3> edgeLights = new();
        List<Vector3> thresholdLights = new();
        List<Vector3> approachLights = new();
        float runwayZ = ArchipelagoTerrain.RunwayCenter.Z;
        for (int i = 0; i < 19; i++)
        {
            float z = runwayZ - 250 + i * (500 / 18.0f);
            edgeLights.Add(new Vector3(-16.68f, 6.56f, z));
            edgeLights.Add(new Vector3(16.68f, 6.56f, z));
        }
        for (int i = -3; i <= 3; i++)
        {
            thresholdLights.Add(new Vector3(i * 4.2f, 6.56f, runwayZ + 257));
        }
        for (int i = 0; i < 4; i++)
        {
            float z = runwayZ + 295 + i * 48;
            approachLights.Add(new Vector3(-16, 1.58f, z));
            approachLights.Add(new Vector3(16, 1.58f, z));
        }

        AddLampStrip("RunwayEdgeLights", edgeLights, amber, new Vector3(0.55f, 0.22f, 0.55f));
        AddLampStrip("RunwayThresholdLights", thresholdLights, green, new Vector3(0.6f, 0.22f, 0.6f));
        AddLampStrip("ApproachLights", approachLights, amber, new Vector3(1.2f, 0.75f, 1.2f));

        const float stripEdge = LaunchAirfields.StripWidth * 0.5f - 2.2f;
        const float lampHeight = LaunchAirfields.DeckCenterY + 0.31f;
        for (int siteIndex = 0; siteIndex < LaunchAirfields.Sites.Length; siteIndex++)
        {
            LaunchAirfields.Site site = LaunchAirfields.Sites[siteIndex];
            List<Vector3> lamps = new(68);
            for (int step = -8; step <= 8; step++)
            {
                float z = step * (LaunchAirfields.DeckLength * 0.06f);
                lamps.Add(site.Center + site.Basis * new Vector3(-LaunchAirfields.StripOffset - stripEdge, lampHeight, z));
                lamps.Add(site.Center + site.Basis * new Vector3(-LaunchAirfields.StripOffset + stripEdge, lampHeight, z));
                lamps.Add(site.Center + site.Basis * new Vector3(LaunchAirfields.StripOffset - stripEdge, lampHeight, z));
                lamps.Add(site.Center + site.Basis * new Vector3(LaunchAirfields.StripOffset + stripEdge, lampHeight, z));
            }
            AddLampStrip($"LaunchAirfieldEdgeLights{siteIndex + 1}", lamps, amber, new Vector3(0.7f, 0.22f, 0.7f));
        }
    }

    private void AddLampStrip(string name, IReadOnlyList<Vector3> lights, Material material, Vector3 size)
    {
        MultiMesh instances = new()
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
            Mesh = new BoxMesh { Size = size, Material = material },
            InstanceCount = lights.Count
        };
        for (int i = 0; i < lights.Count; i++)
        {
            instances.SetInstanceTransform(i, new Transform3D(Basis.Identity, lights[i]));
        }
        AddChild(new MultiMeshInstance3D
        {
            Name = name,
            Multimesh = instances,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            VisibilityRangeEnd = 1450
        });
    }

    private void BuildVolcanoEffects()
    {
        StandardMaterial3D lava = new()
        {
            AlbedoColor = new Color("#6b2517"), EmissionEnabled = true,
            Emission = new Color("#e74d19"), EmissionEnergyMultiplier = 1.15f, Roughness = 0.69f
        };
        ArchipelagoTerrain.AddVisual(this, "CalderaGlow", new CylinderMesh
        {
            Height = 0.9f, TopRadius = 33, BottomRadius = 35, RadialSegments = 28
        }, ArchipelagoTerrain.Vent + Vector3.Down * 4.8f, lava);

        ShaderMaterial smoke = new() { Shader = GD.Load<Shader>("res://shaders/VolcanoSmoke.gdshader") };
        _volcanoSmoke = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
            UseCustomData = true,
            Mesh = new QuadMesh { Material = smoke },
            InstanceCount = 14,
            CustomAabb = new Aabb(ArchipelagoTerrain.Vent + new Vector3(-150, -100, -150), new Vector3(690, 485, 430))
        };
        _Process(0);
        AddChild(new MultiMeshInstance3D
        {
            Name = "VolcanoPlume",
            Multimesh = _volcanoSmoke,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        });
    }

    private void BuildInstancedCoastalTrees(bool render)
    {
        IReadOnlyList<Transform3D> treeTransforms = CoastalFoliage.CreateTransforms();
        CoastalFoliage.AddAircraftObstacles(this, treeTransforms);
        if (!render)
        {
            return;
        }

        MultiMesh mm = new()
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
            Mesh = BuildCoastalPalmMesh(),
            InstanceCount = treeTransforms.Count
        };

        for (int i = 0; i < treeTransforms.Count; i++)
        {
            mm.SetInstanceTransform(i, treeTransforms[i]);
        }

        CoastalTreesMultiMesh = new MultiMeshInstance3D
        {
            Name = "CoastalTreesLOD",
            Multimesh = mm,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            VisibilityRangeEnd = 1650.0f,
            VisibilityRangeEndMargin = 180.0f,
            VisibilityRangeFadeMode = GeometryInstance3D.VisibilityRangeFadeModeEnum.Self
        };
        AddChild(CoastalTreesMultiMesh);
    }

    private static ArrayMesh BuildCoastalPalmMesh()
    {
        SurfaceTool palm = new();
        palm.Begin(Mesh.PrimitiveType.Triangles);
        palm.SetMaterial(new StandardMaterial3D
        {
            VertexColorUseAsAlbedo = true,
            VertexColorIsSrgb = true,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
            Roughness = 0.9f
        });

        Vector3 crown = new(0.8f, 3.6f, 0.2f);
        const int trunkSides = 7;
        const int trunkSegments = 5;
        for (int step = 0; step < trunkSegments; step++)
        {
            float lower = step / (float)trunkSegments;
            float upper = (step + 1) / (float)trunkSegments;
            Vector3 lowerCenter = PalmTrunkCenter(crown, lower);
            Vector3 upperCenter = PalmTrunkCenter(crown, upper);
            float lowerRadius = Mathf.Lerp(0.46f, 0.24f, lower);
            float upperRadius = Mathf.Lerp(0.46f, 0.24f, upper);
            for (int side = 0; side < trunkSides; side++)
            {
                float angle = side * Mathf.Tau / trunkSides;
                float next = (side + 1) * Mathf.Tau / trunkSides;
                Vector3 left = new(Mathf.Cos(angle), 0, Mathf.Sin(angle));
                Vector3 right = new(Mathf.Cos(next), 0, Mathf.Sin(next));
                Color bark = new Color("#66513b").Lerp(new Color("#8a7351"), (step + side % 3) * 0.11f);
                PalmTriangle(palm, bark, lowerCenter + left * lowerRadius, lowerCenter + right * lowerRadius, upperCenter + left * upperRadius);
                PalmTriangle(palm, bark, lowerCenter + right * lowerRadius, upperCenter + right * upperRadius, upperCenter + left * upperRadius);
            }
        }

        const int fronds = 10;
        const int leaflets = 9;
        for (int leaf = 0; leaf < fronds; leaf++)
        {
            float angle = leaf * Mathf.Tau / fronds + Mathf.Sin(leaf * 4.6f) * 0.15f;
            Vector3 along = new(Mathf.Cos(angle), 0, Mathf.Sin(angle));
            Vector3 across = new(-along.Z, 0, along.X);
            float reach = leaf % 2 == 0 ? 4.3f : 3.45f;
            for (int segment = 0; segment < leaflets; segment++)
            {
                float start = segment / (float)leaflets;
                float next = (segment + 1) / (float)leaflets;
                Vector3 rib = PalmFrondCenter(crown, along, reach, start);
                Vector3 nextRib = PalmFrondCenter(crown, along, reach, next);
                if (segment == 0)
                {
                    PalmTriangle(palm, new Color("#647a36"), rib, nextRib - across * 0.18f, nextRib + across * 0.18f);
                    continue;
                }
                float width = Mathf.Sin(start * Mathf.Pi) * (leaf % 2 == 0 ? 0.82f : 0.67f);
                Vector3 tip = rib + along * (0.36f + width * 0.34f) - Vector3.Up * width * 0.65f;
                Color lightLeaf = new Color("#4d702d").Lerp(new Color("#899748"), start * 0.72f);
                Color shadedLeaf = new Color("#335729").Lerp(new Color("#68823b"), start * 0.62f);
                PalmTriangle(palm, lightLeaf, rib, tip - across * width, nextRib);
                PalmTriangle(palm, shadedLeaf, rib, nextRib, tip + across * width);
            }
        }

        palm.GenerateNormals();
        palm.Index();
        return palm.Commit();
    }

    private static Vector3 PalmTrunkCenter(Vector3 crown, float height)
    {
        return new Vector3(crown.X * height * height, Mathf.Lerp(-3.8f, crown.Y, height), crown.Z * height);
    }

    private static Vector3 PalmFrondCenter(Vector3 crown, Vector3 along, float reach, float u)
    {
        return crown + along * (u * reach) + Vector3.Up * (Mathf.Sin(u * Mathf.Pi) * 1.05f - u * u * 1.32f);
    }

    private static void PalmTriangle(SurfaceTool surface, Color color, Vector3 a, Vector3 b, Vector3 c)
    {
        surface.SetColor(color);
        surface.AddVertex(a);
        surface.AddVertex(b);
        surface.AddVertex(c);
    }

    private void BuildLayeredCloudDecks()
    {
        CloudMaterial = new ShaderMaterial { Shader = GD.Load<Shader>("res://shaders/CloudLayer.gdshader") };
        CloudMaterial.SetShaderParameter("cloud_atlas", GD.Load<Texture2D>("res://assets/world/maritime-cumulus-atlas.png"));

        RandomNumberGenerator rng = new() { Seed = 90210UL };
        List<(Vector3 Position, Vector2 Size, int Tile, float Opacity)> horizon = new();
        List<(Vector3 Position, Vector2 Size, int Tile, float Opacity)> upper = new();
        for (int i = 0; i < 23; i++)
        {
            float angle = i * Mathf.Tau / 23 + rng.RandfRange(-0.09f, 0.09f);
            float distance = rng.RandfRange(3300, 6100);
            Vector3 center = new(Mathf.Cos(angle) * distance, rng.RandfRange(240, 485), -1300 + Mathf.Sin(angle) * distance);
            if (Mathf.Abs(center.X - ArchipelagoTerrain.VolcanoCenter.X) < 820 && center.Z < -2800)
            {
                center.X += center.X < 90 ? -950 : 950;
            }
            float width = rng.RandfRange(510, 1030);
            horizon.Add((center, new Vector2(width, width * rng.RandfRange(0.40f, 0.65f)), i % 4, rng.RandfRange(0.56f, 0.88f)));
        }
        for (int i = 0; i < 13; i++)
        {
            Vector3 center = new(rng.RandfRange(-3150, 3150), rng.RandfRange(690, 1170), rng.RandfRange(-4980, 1000));
            float width = rng.RandfRange(510, 960);
            upper.Add((center, new Vector2(width, width * rng.RandfRange(0.65f, 0.95f)), i % 4, rng.RandfRange(0.72f, 0.98f)));
        }
        QuadMesh cloud = new() { Material = CloudMaterial };
        AddCloudDeck("HorizonCumulus", horizon, cloud);
        AddCloudDeck("OverheadCumulus", upper, cloud);
    }

    private void AddCloudDeck(string name, IReadOnlyList<(Vector3 Position, Vector2 Size, int Tile, float Opacity)> clouds, Mesh mesh)
    {
        MultiMesh instances = new()
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
            UseCustomData = true,
            Mesh = mesh,
            InstanceCount = clouds.Count
        };
        for (int i = 0; i < clouds.Count; i++)
        {
            var cloud = clouds[i];
            Basis scale = Basis.FromScale(new Vector3(cloud.Size.X, cloud.Size.Y, 1));
            instances.SetInstanceTransform(i, new Transform3D(scale, cloud.Position));
            instances.SetInstanceCustomData(i, new Color(cloud.Tile / 4.0f, cloud.Opacity, i % 2, 1));
        }
        instances.CustomAabb = new Aabb(new Vector3(-7200, -600, -8500), new Vector3(14400, 2500, 14600));
        AddChild(new MultiMeshInstance3D
        {
            Name = name,
            Multimesh = instances,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        });
    }
}
