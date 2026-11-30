using System;
using System.Collections.Generic;
using Godot;

namespace SkyBattle3D.World;

/// <summary>Azure Coast landmarks built in meters with separate, static gameplay hulls.</summary>
public partial class AzureCoastOffshore : Node3D
{
    internal static readonly Vector3 BridgeCenter = new(35500, 0, 71000);
    private readonly List<(MeshInstance3D Mesh, float Phase)> _flares = new();
    private double _time;

    public override void _Ready()
    {
        bool render = DisplayServer.GetName() != "headless";
        var palette = new Palette();
        BuildBridge(new Landmark(this, "OffshoreBridge", BridgeCenter, render), palette);
        BuildHarbor(new Landmark(this, "IslandHarbor", new Vector3(31200, 0, 66900), render), palette);
        BuildRadar(new Landmark(this, "SeaRadar", new Vector3(24600, 0, 65100), render), palette);
        BuildRig(new Landmark(this, "WestRig", new Vector3(21000, 0, 69800), render), palette);
        BuildRig(new Landmark(this, "EastRig", new Vector3(49100, 0, 70050), render), palette);
        BuildBoat(new Landmark(this, "HarborTug", new Vector3(31300, 0, 65700), render), palette, 0.4f);
        BuildBoat(new Landmark(this, "SurveyBoat", new Vector3(37750, 0, 66340), render), palette, -0.46f);
        BuildBoat(new Landmark(this, "ServiceVessel", new Vector3(48000, 0, 68600), render), palette, 0.76f);
        SetProcess(_flares.Count > 0);
    }

    public override void _Process(double delta)
    {
        _time += delta;
        foreach (var (mesh, phase) in _flares)
        {
            float t = (float)_time + phase;
            mesh.Scale = new Vector3(1 + 0.10f * Mathf.Sin(t * 13),
                1 + 0.16f * Mathf.Sin(t * 9) + 0.10f * Mathf.Sin(t * 17), 1);
        }
    }

    private static void BuildBridge(Landmark m, Palette p)
    {
        // A single solid deck and separate columns leave the center channel open below.
        m.Box(p.Concrete, new Vector3(0, 152, 0), new Vector3(2640, 16, 64), solid: true);
        m.Box(p.Road, new Vector3(0, 161, 0), new Vector3(2630, 2, 58));
        foreach (float end in new[] { -1294f, 1294f })
            m.Box(p.Concrete, new Vector3(end, 78, 0), new Vector3(49, 150, 70), solid: true);
        foreach (float z in new[] { -30f, 30f })
        {
            m.Box(p.Steel, new Vector3(0, 164, z), new Vector3(2630, 3, 2));
            for (int x = -1260; x <= 1260; x += 210)
                m.Box(p.Warm, new Vector3(x, 166, z), new Vector3(6, 2, 3));
        }
        for (int x = -1250; x <= 1250; x += 50)
            m.Box(p.Paint, new Vector3(x, 162.2f, 0), new Vector3(24, 0.2f, 0.8f));

        foreach (float x in new[] { -860f, 860f })
        {
            foreach (float z in new[] { -48f, 48f })
            {
                m.Box(p.Concrete, new Vector3(x, 188, z), new Vector3(35, 424, 34), solid: true);
                m.Box(p.Dark, new Vector3(x, 5, z), new Vector3(58, 16, 60), solid: true);
                m.Box(p.Steel, new Vector3(x, 404, z), new Vector3(38, 14, 38));
                m.Box(p.Red, new Vector3(x, 414, z), new Vector3(9, 6, 9));
                float cableZ = Mathf.Sign(z) * 28;
                float towardChannel = -Mathf.Sign(x);
                for (int stage = 1; stage <= 8; stage++)
                {
                    float run = stage * 88;
                    float high = 253 + 17 * stage;
                    m.Beam(p.Cable, new Vector3(x, high, z), new Vector3(x + towardChannel * run, 164, cableZ), 2.8f);
                    if (run <= 410)
                        m.Beam(p.Cable, new Vector3(x, high, z), new Vector3(x - towardChannel * run, 164, cableZ), 2.8f);
                }
            }
            m.Box(p.Steel, new Vector3(x, 328, 0), new Vector3(24, 19, 102), solid: true);
        }
        m.Finish();
    }

    private static void BuildHarbor(Landmark m, Palette p)
    {
        m.Box(p.Concrete, new Vector3(0, 7, 20), new Vector3(590, 20, 315), solid: true);
        m.Box(p.Concrete, new Vector3(0, 10, 325), new Vector3(108, 14, 400), solid: true);
        m.Box(p.Concrete, new Vector3(-252, 5, -215), new Vector3(84, 16, 360), solid: true);
        m.Box(p.Concrete, new Vector3(236, 4, -165), new Vector3(68, 12, 245), solid: true);
        m.Box(p.Dark, new Vector3(-64, 19, 79), new Vector3(236, 4, 102));
        for (int i = 0; i < 3; i++)
        {
            float x = -135 + i * 102;
            m.Box(p.Paint, new Vector3(x, 38, 117), new Vector3(79, 44, 80), solid: true);
            m.Box(p.Steel, new Vector3(x, 64, 117), new Vector3(85, 9, 86));
            m.Box(p.Dark, new Vector3(x, 29, 76), new Vector3(42, 27, 3));
            m.Box(p.Glass, new Vector3(x, 49, 76), new Vector3(48, 10, 2));
        }
        for (int i = 0; i < 9; i++)
        {
            float x = -215 + i * 46;
            m.Box(i % 3 == 0 ? p.Orange : p.Blue, new Vector3(x, 25, -53), new Vector3(36, 16, 31));
            m.Box(p.Steel, new Vector3(x, 24, -70), new Vector3(35, 14, 1));
        }
        foreach (float x in new[] { -256f, 237f })
        {
            m.Box(p.Orange, new Vector3(x, 57, -95), new Vector3(17, 88, 17), solid: true);
            m.Beam(p.Orange, new Vector3(x, 97, -95), new Vector3(x * 0.38f, 134, -159), 11);
            m.Beam(p.Cable, new Vector3(x * 0.38f, 134, -159), new Vector3(x * 0.38f, 37, -159), 1.7f);
        }
        for (int x = -270; x <= 280; x += 55)
            m.Box(p.Warm, new Vector3(x, 19, -133), new Vector3(5, 4, 3));
        m.Finish();
    }

    private static void BuildRadar(Landmark m, Palette p)
    {
        m.Cylinder(p.Concrete, new Vector3(0, -8, 0), 95, 30, solid: true);
        foreach (Vector2 offset in Corners(54))
        {
            var foot = new Vector3(offset.X, 8, offset.Y);
            var crown = new Vector3(offset.X * 0.31f, 425, offset.Y * 0.31f);
            m.Beam(p.Steel, foot, crown, 14, solid: true);
            m.Beam(p.Blue, foot, new Vector3(offset.X * 1.6f, 99, offset.Y * 1.6f), 12, solid: true);
        }
        Lattice(m, p, 54, 17, 20, 420, 7);
        m.Cylinder(p.Dark, new Vector3(0, 398, 0), 44, 14, solid: true);
        m.Cylinder(p.Steel, new Vector3(0, 428, 0), 32, 39, solid: true);
        m.Ring(p.Dark, 447, 64, 5.5f);
        m.Ring(p.Cyan, 449.5f, 64, 3.4f);
        m.Box(p.Steel, new Vector3(0, 444, 0), new Vector3(121, 6, 13), solid: true);
        m.Cylinder(p.Paint, new Vector3(0, 466, 0), 4, 42, solid: true);
        m.Box(p.Red, new Vector3(0, 490, 0), new Vector3(7, 7, 7));
        m.Finish();
    }

    private void BuildRig(Landmark m, Palette p)
    {
        foreach (Vector2 offset in Corners(60))
        {
            m.Cylinder(p.Dark, new Vector3(offset.X, 28, offset.Y), 13, 74, solid: true);
            m.Box(p.Concrete, new Vector3(offset.X, 4, offset.Y), new Vector3(70, 17, 66), solid: true);
        }
        Lattice(m, p, 60, 55, 6, 73, 2);
        m.Box(p.Steel, new Vector3(0, 77, 0), new Vector3(184, 17, 172), solid: true);
        m.Box(p.Dark, new Vector3(0, 87, 0), new Vector3(172, 4, 160));
        m.Box(p.Paint, new Vector3(31, 101, 18), new Vector3(82, 28, 68), solid: true);
        m.Box(p.Glass, new Vector3(31, 109, -17), new Vector3(71, 8, 2));
        m.Box(p.Orange, new Vector3(42, 118, 18), new Vector3(68, 7, 74));
        m.Cylinder(p.Dark, new Vector3(-99, 84, 43), 49, 8, solid: true);
        m.Cylinder(p.Paint, new Vector3(-99, 89, 43), 34, 1.5f);
        m.Cylinder(p.Road, new Vector3(-99, 90, 43), 30, 1.5f);
        m.Box(p.Paint, new Vector3(-99, 91, 43), new Vector3(20, 1.2f, 4));
        foreach (float x in new[] { -109f, -89f })
            m.Box(p.Paint, new Vector3(x, 91, 43), new Vector3(4, 1.2f, 27));
        m.Box(p.Steel, new Vector3(-38, 145, -34), new Vector3(22, 115, 22), solid: true);
        m.Beam(p.Orange, new Vector3(-38, 198, -34), new Vector3(-111, 224, -57), 10, solid: true);
        m.Beam(p.Cable, new Vector3(-111, 224, -57), new Vector3(-111, 135, -57), 2);
        m.Cylinder(p.Steel, new Vector3(64, 133, -50), 11, 98, solid: true);
        m.Cylinder(p.Orange, new Vector3(64, 174, -50), 12, 13);
        m.Cylinder(p.Dark, new Vector3(64, 181, -50), 13, 5);
        for (int x = -70; x <= 70; x += 35)
            m.Box(p.Warm, new Vector3(x, 91, -81), new Vector3(6, 3, 3));
        m.Finish();
        if (m.Render)
        {
            var flame = new MeshInstance3D
            {
                Mesh = new SphereMesh { Radius = 11, Height = 39, RadialSegments = 8, Rings = 4, Material = p.Flame },
                Position = new Vector3(66, 199, -50),
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                VisibilityRangeEnd = 24000,
                VisibilityRangeEndMargin = 800
            };
            m.Root.AddChild(flame);
            _flares.Add((flame, _flares.Count * 2.1f));
        }
    }

    private static void BuildBoat(Landmark m, Palette p, float heading)
    {
        m.Root.Rotation = new Vector3(0, heading, 0);
        m.Box(p.Steel, new Vector3(0, 3, 6), new Vector3(20, 9, 56), solid: true);
        m.Beam(p.Steel, new Vector3(-8, 3, -19), new Vector3(0, 3, -39), 8);
        m.Beam(p.Steel, new Vector3(8, 3, -19), new Vector3(0, 3, -39), 8);
        m.Box(p.Paint, new Vector3(0, 8, 9), new Vector3(18, 4, 46));
        m.Box(p.Blue, new Vector3(0, 13, 9), new Vector3(14, 8, 18));
        m.Box(p.Glass, new Vector3(0, 14, -0.5f), new Vector3(13, 4, 1));
        m.Cylinder(p.Steel, new Vector3(0, 25, 15), 0.8f, 20);
        m.Box(p.Warm, new Vector3(0, 36, 15), new Vector3(2, 2, 2));
        m.Finish();
    }

    private static Vector2[] Corners(float half) => [new(-half, -half), new(half, -half), new(half, half), new(-half, half)];

    private static void Lattice(Landmark m, Palette p, float baseWidth, float topWidth, float start, float end, int tiers)
    {
        var corners = Corners(1);
        for (int tier = 0; tier < tiers; tier++)
        {
            float low = (float)tier / tiers;
            float high = (float)(tier + 1) / tiers;
            for (int i = 0; i < corners.Length; i++)
            {
                Vector2 a = corners[i];
                Vector2 b = corners[(i + 1) % corners.Length];
                float lowerWidth = Mathf.Lerp(baseWidth, topWidth, low);
                float upperWidth = Mathf.Lerp(baseWidth, topWidth, high);
                float y = Mathf.Lerp(start, end, low);
                float topY = Mathf.Lerp(start, end, high);
                m.Beam(p.Dark, new Vector3(a.X * lowerWidth, y, a.Y * lowerWidth),
                    new Vector3(b.X * lowerWidth, y, b.Y * lowerWidth), 6);
                m.Beam(p.Steel, new Vector3(a.X * lowerWidth, y, a.Y * lowerWidth),
                    new Vector3(b.X * upperWidth, topY, b.Y * upperWidth), 4);
                m.Beam(p.Steel, new Vector3(b.X * lowerWidth, y, b.Y * lowerWidth),
                    new Vector3(a.X * upperWidth, topY, a.Y * upperWidth), 4);
            }
        }
    }

    private sealed class Palette
    {
        public readonly StandardMaterial3D Steel = PaintMaterial("516877", .55f);
        public readonly StandardMaterial3D Dark = PaintMaterial("263c4c", .37f);
        public readonly StandardMaterial3D Concrete = PaintMaterial("969a96", 0);
        public readonly StandardMaterial3D Cable = PaintMaterial("b0bfc1", .52f);
        public readonly StandardMaterial3D Road = PaintMaterial("333b41", 0);
        public readonly StandardMaterial3D Paint = PaintMaterial("ddd7b9", 0);
        public readonly StandardMaterial3D Blue = PaintMaterial("2f6382", .26f);
        public readonly StandardMaterial3D Orange = PaintMaterial("b36031", .22f);
        public readonly StandardMaterial3D Glass = PaintMaterial("448ca1", .40f);
        public readonly StandardMaterial3D Red = PaintMaterial("ff423e", 0, 2);
        public readonly StandardMaterial3D Cyan = PaintMaterial("36e9ff", 0, 2.5f);
        public readonly StandardMaterial3D Warm = PaintMaterial("ffd88c", 0, 1.8f);
        public readonly StandardMaterial3D Flame = PaintMaterial("ff8e32", 0, 3.6f);

        private static StandardMaterial3D PaintMaterial(string rgb, float metal, float glow = 0)
        {
            var color = new Color(rgb);
            return new StandardMaterial3D
            {
                AlbedoColor = color, Metallic = metal, Roughness = .72f,
                EmissionEnabled = glow > 0, Emission = color, EmissionEnergyMultiplier = glow
            };
        }
    }

    // Bake primitive parts into one mesh per landmark so distant scenery stays cheap.
    private sealed class Landmark
    {
        private static readonly BoxMesh BoxMesh = new() { Size = Vector3.One };
        private static readonly CylinderMesh CylinderMesh = new()
        {
            TopRadius = .5f, BottomRadius = .5f, Height = 1, RadialSegments = 12, Rings = 0
        };
        private readonly Dictionary<Material, SurfaceTool> _surfaces = new();
        private StaticBody3D? _collision;
        public Node3D Root { get; }
        public bool Render { get; }

        public Landmark(Node3D parent, string name, Vector3 origin, bool render)
        {
            Root = new Node3D { Name = name, Position = origin };
            parent.AddChild(Root);
            Render = render;
        }

        public void Box(Material paint, Vector3 center, Vector3 size, bool solid = false)
        {
            Add(BoxMesh, paint, Basis.Identity, center, size);
            if (solid) Hull(new BoxShape3D { Size = size }, Basis.Identity, center);
        }

        public void Cylinder(Material paint, Vector3 center, float radius, float height, bool solid = false)
        {
            Add(CylinderMesh, paint, Basis.Identity, center, new Vector3(radius * 2, height, radius * 2));
            if (solid) Hull(new CylinderShape3D { Radius = radius, Height = height }, Basis.Identity, center);
        }

        public void Beam(Material paint, Vector3 start, Vector3 end, float width, bool solid = false)
        {
            Vector3 along = (end - start).Normalized();
            Vector3 reference = Mathf.Abs(along.Y) > .9f ? Vector3.Right : Vector3.Up;
            Vector3 right = along.Cross(reference).Normalized();
            var basis = new Basis(right, along, right.Cross(along));
            Vector3 center = (start + end) / 2;
            var size = new Vector3(width, start.DistanceTo(end), width);
            Add(BoxMesh, paint, basis, center, size);
            if (solid) Hull(new BoxShape3D { Size = size }, basis, center);
        }

        public void Ring(Material paint, float y, float radius, float width)
        {
            const int sides = 36;
            for (int i = 0; i < sides; i++)
            {
                float alpha = Mathf.Tau * i / sides;
                float beta = Mathf.Tau * (i + 1) / sides;
                Beam(paint, new Vector3(radius * Mathf.Cos(alpha), y, radius * Mathf.Sin(alpha)),
                    new Vector3(radius * Mathf.Cos(beta), y, radius * Mathf.Sin(beta)), width);
            }
        }

        private void Add(Mesh primitive, Material paint, Basis basis, Vector3 center, Vector3 size)
        {
            if (!Render) return;
            if (!_surfaces.TryGetValue(paint, out SurfaceTool? surface))
            {
                surface = new SurfaceTool();
                surface.Begin(Mesh.PrimitiveType.Triangles);
                _surfaces.Add(paint, surface);
            }
            surface.AppendFrom(primitive, 0, new Transform3D(basis.ScaledLocal(size), center));
        }

        private void Hull(Shape3D shape, Basis basis, Vector3 center)
        {
            if (_collision == null)
            {
                _collision = new StaticBody3D { Name = "StructureCollision", CollisionLayer = 1, CollisionMask = 0 };
                Root.AddChild(_collision);
            }
            _collision.AddChild(new CollisionShape3D { Shape = shape, Transform = new Transform3D(basis, center) });
        }

        public void Finish()
        {
            if (!Render) return;
            var mesh = new ArrayMesh();
            foreach (var (paint, surface) in _surfaces)
            {
                surface.SetMaterial(paint);
                surface.Commit(mesh);
                surface.Dispose();
            }
            Root.AddChild(new MeshInstance3D
            {
                Mesh = mesh, CastShadow = GeometryInstance3D.ShadowCastingSetting.On
            });
        }
    }
}
