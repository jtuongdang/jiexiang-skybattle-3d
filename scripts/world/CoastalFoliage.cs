using System.Collections.Generic;
using Godot;
using SkyBattle3D.Domination;

namespace SkyBattle3D.World;

/// <summary>Shared tree layout and collision volumes for the rendered world and dedicated server.</summary>
internal static class CoastalFoliage
{
    public static List<Transform3D> CreateTransforms()
    {
        RandomNumberGenerator rng = new() { Seed = 20261127UL };
        List<Transform3D> treeTransforms = new();
        // Populate trees along east & west grassy shoulders of the runway island (clear of 36m asphalt deck)
        for (int i = 0; i < 160; i++)
        {
            float side = i % 2 == 0 ? -1.0f : 1.0f;
            float x = side * rng.RandfRange(25.0f, 48.0f);
            float z = rng.RandfRange(-390.0f, 105.0f);
            // Keep clear of hangar & tower zone on east side
            if (x > 20.0f && z < -95.0f && z > -210.0f)
            {
                continue;
            }

            float scale = rng.RandfRange(0.75f, 1.35f);
            Basis b = Basis.Identity.Rotated(Vector3.Up, rng.RandfRange(0.0f, Mathf.Tau)).Scaled(new Vector3(scale, scale, scale));
            treeTransforms.Add(new Transform3D(b, new Vector3(x, 6.0f + 3.8f * scale, z)));
        }

        // Trees on crown of SecondaryCliffIsland (-240, 89, -1080) & CentralEmeraldAtoll (130, 42, -1620)
        ScatterCrownTrees(rng, treeTransforms, new Vector3(-240.0f, 92.0f, -1080.0f), 68.0f, 75);
        ScatterCrownTrees(rng, treeTransforms, new Vector3(130.0f, 42.0f, -1620.0f), 62.0f, 75);
        ScatterCrownTrees(rng, treeTransforms, new Vector3(-420.0f, 55.0f, -1780.0f), 48.0f, 50);
        ScatterCrownTrees(rng, treeTransforms, DominationSimulation.ZoneCCenter + new Vector3(-52, 4.5f, 68), 14, 9);
        ScatterCrownTrees(rng, treeTransforms, DominationSimulation.ZoneCCenter + new Vector3(59, 4.5f, -61), 13, 7);

        return treeTransforms;
    }

    public static void AddAircraftObstacles(Node3D parent, IReadOnlyList<Transform3D> trees)
    {
        StaticBody3D foliage = new()
        {
            Name = "CoastalTreeColliders",
            CollisionLayer = 0b1000,
            CollisionMask = 0
        };
        parent.AddChild(foliage);

        // Share collider resources between nearly identical sizes. Offsets retain the exact visual transform.
        Dictionary<int, (Shape3D Trunk, Shape3D Crown)> sizes = new();
        foreach (Transform3D tree in trees)
        {
            int sizeKey = Mathf.RoundToInt(tree.Basis.X.Length() * 16.0f);
            if (!sizes.TryGetValue(sizeKey, out var shapes))
            {
                float scale = sizeKey / 16.0f;
                shapes = (
                    new CapsuleShape3D { Radius = 0.48f * scale, Height = 7.4f * scale },
                    new CylinderShape3D { Radius = 3.6f * scale, Height = 2.7f * scale });
                sizes.Add(sizeKey, shapes);
            }

            foliage.AddChild(new CollisionShape3D { Position = tree * new Vector3(0.35f, 0.0f, 0.1f), Shape = shapes.Trunk });
            foliage.AddChild(new CollisionShape3D { Position = tree * new Vector3(0.8f, 3.2f, 0.2f), Shape = shapes.Crown });
        }
    }

    private static void ScatterCrownTrees(
        RandomNumberGenerator rng,
        List<Transform3D> list,
        Vector3 center,
        float radius,
        int count)
    {
        for (int i = 0; i < count; i++)
        {
            float angle = rng.RandfRange(0.0f, Mathf.Tau);
            float r = Mathf.Sqrt(rng.Randf()) * radius;
            float scale = rng.RandfRange(0.85f, 1.45f);
            Basis b = Basis.Identity.Rotated(Vector3.Up, angle).Scaled(new Vector3(scale, scale, scale));
            list.Add(new Transform3D(
                b,
                new Vector3(center.X + Mathf.Cos(angle) * r, center.Y + 3.5f * scale, center.Z + Mathf.Sin(angle) * r)));
        }
    }
}
