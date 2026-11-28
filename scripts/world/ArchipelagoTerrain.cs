using Godot;
using SkyBattle3D.Domination;

namespace SkyBattle3D.World;

/// <summary>Builds the same island surfaces and obstacle shapes in the flight scene and on the server.</summary>
internal static class ArchipelagoTerrain
{
    private enum Surface { Coast = 0, Sand = 1, Ash = 4, Radome = 5 }

    internal readonly record struct Island(
        string Name, Vector3 Center, float Foot, float Crown, float Height, float Phase,
        float Reef, float EastLimit = float.PositiveInfinity);

    internal static readonly Vector3 RunwayCenter = new(0, 0, -140);
    internal static readonly Vector3 VolcanoCenter = new(90, 0, -4050);
    internal static readonly Vector3 Vent = VolcanoCenter + new Vector3(9, 548, -14);

    internal static readonly Island[] Islands =
    {
        new("WestRunwayCliff", new(-88, 0, -220), 59, 28, 58, 0.31f, 0, -24),
        new("RunwayNorthHeadland", new(-76, 0, -345), 74, 32, 79, 1.84f, 176, -24),
        new("SecondaryCliffIsland", new(-240, 0, -1080), 187, 92, 92, 2.55f, 310),
        new("WestSeaStack", new(180, 0, -1240), 40, 15, 118, 3.2f, 116),
        new("EastSeaStack", new(290, 0, -1275), 42, 14, 105, 0.43f, 116),
        new("CentralEmeraldAtoll", new(130, 0, -1620), 118, 74, 42, 0.80f, 290),
        new("WestLagoonIsland", new(-420, 0, -1780), 108, 60, 55, 3.59f, 290),
        new("EastTwinPeakA", new(455, 0, -1910), 120, 48, 88, 1.19f, 320),
        new("EastTwinPeakB", new(525, 0, -1980), 82, 28, 64, 5.6f, 0),
        new("NorthChannelIslet", new(-150, 0, -2380), 94, 54, 48, 1.26f, 275),
        new("OuterWestMesa", new(-640, 0, -2680), 165, 91, 105, 2.24f, 390),
        new("OuterEastRidge", new(590, 0, -2820), 155, 78, 96, 4.73f, 370)
    };

    // Underwater foot, beach, broken terraces and crown. Heights/crowns stay at the authored elevations.
    private static readonly Vector2[] IslandProfile =
    {
        new(-0.075f, 1.08f), new(0.02f, 1.0f), new(0.14f, 0.91f), new(0.35f, 0.79f),
        new(0.53f, 0.64f), new(0.72f, 0.50f), new(0.89f, 0.27f), new(1.0f, 0.0f)
    };

    private static readonly Vector2[] VolcanoProfile =
    {
        new(-24, 782), new(9, 720), new(46, 644), new(96, 559), new(151, 472), new(215, 392),
        new(282, 316), new(356, 246), new(433, 176), new(502, 112), new(574, 66), new(552, 46)
    };

    internal static void Build(Node3D parent, Shader? surfaceShader)
    {
        ShaderMaterial? coast = MakeMaterial(surfaceShader, Surface.Coast);
        ShaderMaterial? basalt = MakeMaterial(surfaceShader, Surface.Ash);
        AddLand(parent, "RunwayCoast", RunwayCenter, MakeRunwayCoast(), coast);
        foreach (Island island in Islands)
        {
            AddLand(parent, island.Name, island.Center, MakeIsland(island), coast);
        }
        AddLand(parent, "DistantVolcanoLandmark", VolcanoCenter, MakeVolcano(), basalt);
        BuildLaunchAirfields(parent, coast);
    }

    private static void BuildLaunchAirfields(Node3D parent, Material? coast)
    {
        Shader? asphalt = coast != null ? GD.Load<Shader>("res://shaders/RunwaySurface.gdshader") : null;
        BoxMesh deck = new() { Size = new Vector3(LaunchAirfields.StripWidth, 0.5f, LaunchAirfields.DeckLength) };
        BoxMesh shelter = new() { Size = new Vector3(15, 9, 26) };
        StandardMaterial3D? concrete = asphalt != null
            ? new StandardMaterial3D { AlbedoColor = new Color("#adb2b0"), Roughness = 0.82f } : null;

        for (int index = 0; index < LaunchAirfields.Sites.Length; index++)
        {
            LaunchAirfields.Site site = LaunchAirfields.Sites[index];
            StaticBody3D root = AddLand(parent, $"LaunchAirfield{index + 1}", site.Center, MakeRunwayCoast(2.15f), coast);
            root.Basis = site.Basis;
            foreach (int side in new[] { -1, 1 })
            {
                Vector3 strip = new(side * LaunchAirfields.StripOffset, LaunchAirfields.DeckCenterY, 0);
                ShaderMaterial? material = null;
                if (asphalt != null)
                {
                    material = new ShaderMaterial { Shader = asphalt };
                    Vector3 center = site.Center + site.Basis * strip;
                    material.SetShaderParameter("runway_center", new Vector2(center.X, center.Z));
                    material.SetShaderParameter("runway_right", new Vector2(site.Basis.X.X, site.Basis.X.Z));
                    material.SetShaderParameter("runway_back", new Vector2(site.Basis.Z.X, site.Basis.Z.Z));
                    material.SetShaderParameter("runway_width_scale", 34 / LaunchAirfields.StripWidth);
                }
                AddSolid(root, side < 0 ? "WestStrip" : "EastStrip", deck, strip, material);
            }
            AddSolid(root, "OperationsShelter", shelter, new Vector3(115, 10.5f, 36), concrete);
            if (asphalt != null)
            {
                root.AddChild(new Label3D
                {
                    Name = "AirfieldMarking",
                    Text = $"RWY {index + 1:00}",
                    Position = new Vector3(0, 6.47f, 209),
                    Rotation = new Vector3(-Mathf.Pi / 2, 0, 0),
                    FontSize = 96,
                    PixelSize = 0.085f,
                    Modulate = new Color("#e5e1cd"),
                    OutlineSize = 0
                });
            }
        }
    }

    internal static void BuildCaptureIslands(Node3D parent, Shader? surfaceShader)
    {
        bool render = surfaceShader != null;
        ShaderMaterial? coast = MakeMaterial(surfaceShader, Surface.Coast);
        ShaderMaterial? sand = MakeMaterial(surfaceShader, Surface.Sand);
        StaticBody3D command = AddLand(parent, "PointA_CommandCitadelIsland", DominationSimulation.ZoneACenter,
            MakeIsland(new Island("Command", Vector3.Zero, 139, 86, 38, 4.0f, 0)), coast);
        StaticBody3D lighthouse = AddLand(parent, "PointC_TwinArchLighthouseIsland", DominationSimulation.ZoneCCenter,
            MakeIsland(new Island("Lighthouse", Vector3.Zero, 152, 102, 4.5f, 4.7f, 0)), sand);

        StandardMaterial3D? concrete = render ? new() { AlbedoColor = new Color("#9e9885"), Roughness = 0.89f } : null;
        StandardMaterial3D? darkTrim = render ? new() { AlbedoColor = new Color("#3a4b50"), Roughness = 0.54f, Metallic = 0.34f } : null;
        ShaderMaterial? dome = MakeMaterial(surfaceShader, Surface.Radome);
        AddSolid(command, "Fortification", new CylinderMesh
        {
            BottomRadius = 68, TopRadius = 57, Height = 18, RadialSegments = 6
        }, new Vector3(0, 43, 0), concrete);
        AddSolid(command, "OperationsDeck", new CylinderMesh
        {
            BottomRadius = 44, TopRadius = 43, Height = 9, RadialSegments = 6
        }, new Vector3(0, 55, 0), darkTrim);
        AddSolid(command, "RadarDome", new SphereMesh
        {
            Radius = 22, Height = 44, RadialSegments = 18, Rings = 12
        }, new Vector3(0, 61, 0), dome);
        if (darkTrim != null && concrete != null)
        {
            AddCommandDetails(command, concrete, darkTrim);
        }

        AddSolid(lighthouse, "BasaltArch", MakeArch(), Vector3.Zero, coast);
        AddLand(lighthouse, "WestArchBoulders", new Vector3(-88, 0, -12),
            MakeIsland(new Island("WestArchBoulders", Vector3.Zero, 39, 12, 20, 3.5f, 0)), coast);
        AddLand(lighthouse, "EastArchBoulders", new Vector3(88, 0, 15),
            MakeIsland(new Island("EastArchBoulders", Vector3.Zero, 51, 17, 28, 0.91f, 0)), coast);
        StandardMaterial3D? white = render ? new() { AlbedoColor = new Color("#e9d8b7"), Roughness = 0.72f } : null;
        StandardMaterial3D? red = render ? new() { AlbedoColor = new Color("#a73d2a"), Roughness = 0.75f } : null;
        for (int i = 0; i < 4; i++)
        {
            float radius = 8.6f - i * 0.64f;
            AddSolid(lighthouse, $"LighthouseBand{i}", new CylinderMesh
            {
                BottomRadius = radius, TopRadius = radius - 0.64f, Height = 8, RadialSegments = 20
            }, new Vector3(0, 131 + i * 8, 0), i % 2 == 0 ? white : red);
        }
        AddSolid(lighthouse, "LanternGallery", new CylinderMesh
        {
            TopRadius = 8, BottomRadius = 8, Height = 2, RadialSegments = 20
        }, new Vector3(0, 160, 0), darkTrim);
        StandardMaterial3D? lamp = render ? new()
        {
            AlbedoColor = new Color("#ffdda6"), EmissionEnabled = true,
            Emission = new Color("#ffbb6b"), EmissionEnergyMultiplier = 1.65f, Roughness = 0.32f
        } : null;
        AddSolid(lighthouse, "BeaconLantern", new CylinderMesh
        {
            TopRadius = 4.9f, BottomRadius = 4.9f, Height = 5, RadialSegments = 16
        }, new Vector3(0, 163.5f, 0), lamp);
        AddSolid(lighthouse, "LanternRoof", new CylinderMesh
        {
            TopRadius = 0.5f, BottomRadius = 6.3f, Height = 4, RadialSegments = 16
        }, new Vector3(0, 168, 0), red);
    }

    internal static void BuildRunwayStructures(Node3D parent, bool render)
    {
        StaticBody3D airfield = new() { Name = "RunwayStructures", CollisionLayer = 1, CollisionMask = 0 };
        parent.AddChild(airfield);
        StandardMaterial3D? concrete = render ? new() { AlbedoColor = new Color("#a8a299"), Roughness = 0.86f } : null;
        StandardMaterial3D? metal = render ? new() { AlbedoColor = new Color("#647277"), Roughness = 0.65f, Metallic = 0.20f } : null;
        StandardMaterial3D? glazing = render ? new() { AlbedoColor = new Color("#304f59"), Roughness = 0.24f, Metallic = 0.26f } : null;

        AddSolid(airfield, "Hangar", new BoxMesh { Size = new Vector3(22, 10, 34) }, new Vector3(34, 11, -130), concrete);
        AddSolid(airfield, "HangarRoof", MakeHangarRoof(), new Vector3(34, 15.9f, -130), metal);
        AddSolid(airfield, "TowerShaft", new BoxMesh { Size = new Vector3(8, 25, 8) }, new Vector3(34, 18.5f, -185), concrete);
        AddSolid(airfield, "TowerCab", new BoxMesh { Size = new Vector3(10.6f, 4.2f, 10.6f) }, new Vector3(34, 32.5f, -185), glazing);
        AddSolid(airfield, "TowerRoof", new BoxMesh { Size = new Vector3(11.6f, 0.65f, 11.6f) }, new Vector3(34, 34.7f, -185), metal);

        if (concrete != null && metal != null && glazing != null)
        {
            AddVisual(airfield, "HangarShutter", new BoxMesh { Size = new Vector3(18, 7.7f, 0.35f) },
                new Vector3(34, 10, -112.94f), metal);
            BoxMesh seam = new() { Size = new Vector3(0.12f, 7.65f, 0.1f) };
            for (int i = -4; i <= 4; i++)
            {
                AddVisual(airfield, "ShutterSeam", seam, new Vector3(34 + i * 1.8f, 10, -112.72f), glazing);
            }
            AddVisual(airfield, "TowerCabSill", new BoxMesh { Size = new Vector3(11.0f, 0.42f, 11.0f) },
                new Vector3(34, 30.75f, -185), concrete);
            BoxMesh mullion = new() { Size = new Vector3(0.24f, 3.6f, 0.24f) };
            for (int i = -2; i <= 2; i++)
            {
                AddVisual(airfield, "CabMullion", mullion, new Vector3(34 + i * 2.55f, 32.55f, -179.67f), metal);
                AddVisual(airfield, "CabMullion", mullion, new Vector3(39.33f, 32.55f, -185 + i * 2.55f), metal);
            }
            AddVisual(airfield, "TowerAntenna", new CylinderMesh { TopRadius = 0.13f, BottomRadius = 0.19f, Height = 5.4f, RadialSegments = 6 },
                new Vector3(36, 37.5f, -186), metal);
        }
    }

    private static ShaderMaterial? MakeMaterial(Shader? shader, Surface surface)
    {
        if (shader == null)
        {
            return null;
        }

        ShaderMaterial material = new() { Shader = shader };
        material.SetShaderParameter("surface_kind", (int)surface);
        material.SetShaderParameter("rock_albedo", GD.Load<Texture2D>("res://assets/world/coastal-basalt.png"));
        return material;
    }

    private static void AddSolid(StaticBody3D parent, string name, Mesh mesh, Vector3 position, Material? material)
    {
        parent.AddChild(new CollisionShape3D
        {
            Name = name + "Collision",
            Position = position,
            Shape = mesh.CreateTrimeshShape()
        });
        if (material != null)
        {
            AddVisual(parent, name, mesh, position, material);
        }
    }

    internal static void AddVisual(Node3D parent, string name, Mesh mesh, Vector3 position, Material material)
    {
        parent.AddChild(new MeshInstance3D
        {
            Name = name,
            Mesh = mesh,
            Position = position,
            MaterialOverride = material
        });
    }

    private static StaticBody3D AddLand(Node3D parent, string name, Vector3 position, Mesh mesh, Material? material)
    {
        StaticBody3D body = new() { Name = name, Position = position, CollisionLayer = 1, CollisionMask = 0 };
        parent.AddChild(body);
        AddSolid(body, "Surface", mesh, Vector3.Zero, material);
        return body;
    }

    private static ArrayMesh MakeIsland(Island island)
    {
        const int sides = 44;
        Vector3[,] rings = new Vector3[IslandProfile.Length, sides];
        for (int level = 0; level < IslandProfile.Length; level++)
        {
            Vector2 profile = IslandProfile[level];
            for (int side = 0; side < sides; side++)
            {
                float angle = side * Mathf.Tau / sides;
                float ridge = Mathf.Sin(angle * 3 + island.Phase) * 0.13f
                    + Mathf.Cos(angle * 7 - island.Phase + profile.X * 1.1f) * 0.087f
                    + Mathf.Sin(angle * 13 + level * 0.6f + island.Phase) * 0.048f;
                float slope = Mathf.Max(0, Mathf.Sin(profile.X * Mathf.Pi));
                float radius = Mathf.Lerp(island.Crown, island.Foot, profile.Y) * (1 + ridge);
                float x = Mathf.Min(Mathf.Cos(angle) * radius, island.EastLimit - island.Center.X);
                float y = island.Height * (profile.X + slope * Mathf.Sin(angle * 5 + island.Phase) * 0.053f);
                rings[level, side] = new Vector3(x, y, Mathf.Sin(angle) * radius);
            }
        }
        return CloseRings(rings, Vector3.Up * island.Height);
    }

    private static ArrayMesh MakeRunwayCoast(float widthScale = 1)
    {
        const int sides = 64;
        Vector3[] profile = { new(133, -3.2f, 331), new(116, 0.25f, 316), new(91, 2.6f, 311), new(57, 6, 285) };
        Vector3[,] rings = new Vector3[profile.Length, sides];
        for (int level = 0; level < profile.Length; level++)
        {
            Vector3 tier = profile[level];
            for (int side = 0; side < sides; side++)
            {
                float angle = side * Mathf.Tau / sides;
                float x = Mathf.Cos(angle);
                float z = Mathf.Sign(Mathf.Sin(angle)) * Mathf.Pow(Mathf.Abs(Mathf.Sin(angle)), 0.6f);
                float scallop = 1 + (Mathf.Sin(angle * 3 + 1.2f) * 0.09f + Mathf.Cos(angle * 5) * 0.045f) * (3 - level) / 3;
                float coastBlend = (3 - level) / 3.0f;
                float shoreZ = z * tier.Z * scallop;
                // The low shoreline meanders around the level platform and a shallow eastern cove.
                float inletOffset = (shoreZ - 68) / 74;
                float inlet = 1 - (x > 0 ? 0.17f * Mathf.Exp(-inletOffset * inletOffset) * coastBlend : 0);
                float eastShift = Mathf.Sin(shoreZ * 0.011f + 0.8f) * 11 * coastBlend;
                rings[level, side] = new Vector3(
                    (Mathf.Sign(x) * Mathf.Pow(Mathf.Abs(x), 0.55f) * tier.X * scallop * inlet + eastShift) * widthScale,
                    tier.Y,
                    shoreZ);
            }
        }
        return CloseRings(rings, Vector3.Up * 6);
    }

    private static ArrayMesh MakeVolcano()
    {
        const int sides = 80;
        Vector3[,] rings = new Vector3[VolcanoProfile.Length, sides];
        for (int level = 0; level < VolcanoProfile.Length; level++)
        {
            Vector2 tier = VolcanoProfile[level];
            float rimBlend = Mathf.SmoothStep(0, 580, tier.X);
            for (int side = 0; side < sides; side++)
            {
                float angle = side * Mathf.Tau / sides;
                float flank = 1 + Mathf.Cos(angle * 3 - 0.7f) * 0.12f
                    + Mathf.Sin(angle * 7 + tier.X * 0.006f) * 0.13f + Mathf.Cos(angle * 15) * 0.07f;
                float ridgeHeight = (Mathf.Sin(angle * 4 + 1.2f) * 15 + Mathf.Cos(angle * 9) * 6)
                    * Mathf.Clamp((tier.X + 24) / 275, 0, 1);
                rings[level, side] = new Vector3(
                    tier.Y * Mathf.Cos(angle) * flank + 9 * rimBlend,
                    tier.X + ridgeHeight,
                    tier.Y * Mathf.Sin(angle) * flank * 0.87f - 14 * rimBlend);
            }
        }
        return CloseRings(rings, Vent - VolcanoCenter - Vector3.Up * 6);
    }

    private static ArrayMesh MakeArch()
    {
        const int spans = 32;
        const int sides = 20;
        Vector3[,] rings = new Vector3[spans + 1, sides];
        for (int span = 0; span <= spans; span++)
        {
            float angle = Mathf.Pi * span / spans;
            float rise = Mathf.Sin(angle);
            Vector3 center = new(-76 * Mathf.Cos(angle), -15 + 124 * rise, Mathf.Sin(angle * 3) * 3);
            Vector3 outward = new Vector3(-124 * Mathf.Cos(angle), 76 * rise, 0).Normalized();
            for (int side = 0; side < sides; side++)
            {
                float phase = side * Mathf.Tau / sides;
                float edge = Mathf.Lerp(31, 19, rise) + Mathf.Sin(phase * 3 + angle * 5) * 3
                    + Mathf.Sin(angle * 12 - phase * 7) * 2;
                rings[span, side] = center + outward * (Mathf.Sin(phase) * edge)
                    + Vector3.Back * (Mathf.Cos(phase) * (edge + 2));
            }
        }
        return CloseRings(rings, new Vector3(76, -15, 0));
    }

    private static ArrayMesh MakeHangarRoof()
    {
        const int sides = 32;
        Vector3[,] rings = new Vector3[2, sides];
        for (int side = 0; side < sides; side++)
        {
            float angle = side * Mathf.Tau / sides;
            float x = Mathf.Cos(angle) * 11.45f;
            float y = Mathf.Max(-0.3f, Mathf.Sin(angle) * 4.25f);
            rings[0, side] = new Vector3(x, y, 17.4f);
            rings[1, side] = new Vector3(x, y, -17.4f);
        }
        return CloseRings(rings, new Vector3(0, 0, -17.4f), new Vector3(0, 0, 17.4f));
    }

    private static ArrayMesh CloseRings(Vector3[,] rings, Vector3 capCenter, Vector3? firstCapCenter = null)
    {
        SurfaceTool surface = new();
        surface.Begin(Mesh.PrimitiveType.Triangles);
        int top = rings.GetLength(0) - 1;
        int sides = rings.GetLength(1);
        for (int level = 0; level < top; level++)
        {
            for (int side = 0; side < sides; side++)
            {
                int next = (side + 1) % sides;
                surface.AddVertex(rings[level, side]);
                surface.AddVertex(rings[level, next]);
                surface.AddVertex(rings[level + 1, side]);
                surface.AddVertex(rings[level, next]);
                surface.AddVertex(rings[level + 1, next]);
                surface.AddVertex(rings[level + 1, side]);
            }
        }
        for (int side = 0; side < sides; side++)
        {
            int next = (side + 1) % sides;
            surface.AddVertex(capCenter);
            surface.AddVertex(rings[top, side]);
            surface.AddVertex(rings[top, next]);
            if (firstCapCenter is Vector3 first)
            {
                surface.AddVertex(first);
                surface.AddVertex(rings[0, next]);
                surface.AddVertex(rings[0, side]);
            }
        }
        surface.GenerateNormals();
        surface.Index();
        return surface.Commit();
    }

    private static void AddCommandDetails(Node3D command, Material concrete, Material trim)
    {
        BoxMesh window = new() { Size = new Vector3(9, 2.8f, 1.25f) };
        BoxMesh pier = new() { Size = new Vector3(3.4f, 12, 6.5f) };
        for (int side = 0; side < 6; side++)
        {
            float angle = side * Mathf.Tau / 6 + Mathf.Pi / 6;
            Node3D facade = new()
            {
                Position = new Vector3(Mathf.Sin(angle) * 51.45f, 0, Mathf.Cos(angle) * 51.45f),
                Rotation = new Vector3(0, angle, 0)
            };
            command.AddChild(facade);
            for (int i = -1; i <= 1; i++)
            {
                AddVisual(facade, "ObservationWindow", window, new Vector3(i * 13, 47, 0), trim);
            }
            AddVisual(facade, "Buttress", pier, new Vector3(-21, 41, 1.1f), concrete);
            AddVisual(facade, "Buttress", pier, new Vector3(21, 41, 1.1f), concrete);
        }
    }
}
