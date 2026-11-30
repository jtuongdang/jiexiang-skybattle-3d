using System;
using System.Buffers.Binary;
using System.Threading;
using Godot;

namespace SkyBattle3D.World;

/// <summary>CPU-side decoding shared by the overview and the background detail builder.</summary>
internal static class AzureCoastTerrain
{
    public const int TilesPerSide = 8;
    public const int TileCount = TilesPerSide * TilesPerSide;
    public const int SampleCount = 129;
    public const int SampleSpacing = 125;
    public const int TileSize = (SampleCount - 1) * SampleSpacing;
    public const int HalfWidth = TileSize * TilesPerSide / 2;
    private const int SampleBytes = 10;
    public const int TileBytes = SampleCount * SampleCount * SampleBytes;
    public const int HeaderBytes = 4;
    public const int PropBytes = 29;

    public static Vector2I TileCell(int tile) => new(tile % TilesPerSide, tile / TilesPerSide);

    public static Vector3 TileOrigin(Vector2I cell) =>
        new(TileSize * cell.X - HalfWidth, 0, TileSize * cell.Y - HalfWidth);

    public static Vector2I CellAt(Vector3 position) => new(
        (int)MathF.Floor((position.X + HalfWidth) / TileSize),
        (int)MathF.Floor((position.Z + HalfWidth) / TileSize));

    public static float HeightAtSample(byte[] pack, int tile, int x, int z) =>
        BinaryPrimitives.ReadSingleLittleEndian(pack.AsSpan(SampleOffset(tile, x, z), 4));

    private static int SampleOffset(int tile, int x, int z) =>
        HeaderBytes + tile * TileBytes + (z * SampleCount + x) * SampleBytes;

    public static Surface BuildSurface(byte[] pack, int tile, int stride, CancellationToken cancellation = default)
    {
        int side = (SampleCount - 1) / stride + 1;
        int topCount = side * side;
        var positions = new Vector3[topCount + 4 * side];
        var normals = new Vector3[positions.Length];
        var colors = new Color[positions.Length];
        for (int z = 0; z < side; z++)
        {
            cancellation.ThrowIfCancellationRequested();
            for (int x = 0; x < side; x++)
            {
                int p = z * side + x;
                int offset = SampleOffset(tile, x * stride, z * stride);
                float height = BinaryPrimitives.ReadSingleLittleEndian(pack.AsSpan(offset, 4));
                positions[p] = new Vector3(x * stride * SampleSpacing, height, z * stride * SampleSpacing);
                colors[p] = new Color(pack[offset + 4] / 255f, pack[offset + 5] / 255f, pack[offset + 6] / 255f);
                normals[p] = new Vector3(
                    unchecked((sbyte)pack[offset + 7]), unchecked((sbyte)pack[offset + 8]),
                    unchecked((sbyte)pack[offset + 9])).Normalized();
            }
        }

        int edge = side - 1;
        var indices = new int[edge * edge * 6 + 4 * edge * 6];
        int index = 0;
        for (int z = 0; z < edge; z++)
        {
            for (int x = 0; x < edge; x++)
            {
                int a = z * side + x;
                // Match the HeightMapShape3D diagonal between the east and south vertices.
                indices[index++] = a;
                indices[index++] = a + 1;
                indices[index++] = a + side;
                indices[index++] = a + 1;
                indices[index++] = a + side + 1;
                indices[index++] = a + side;
            }
        }

        // Skirts cover the vertical gap while the adjoining tile uses coarser samples.
        for (int direction = 0; direction < 4; direction++)
        {
            int previous = -1;
            for (int i = 0; i < side; i++)
            {
                int top = direction switch
                {
                    0 => i,
                    1 => i * side + edge,
                    2 => edge * side + edge - i,
                    _ => (edge - i) * side
                };
                int bottom = topCount + direction * side + i;
                positions[bottom] = positions[top] - new Vector3(0, 1450, 0);
                normals[bottom] = normals[top];
                colors[bottom] = colors[top];
                if (i > 0)
                {
                    indices[index++] = previous;
                    indices[index++] = bottom - 1;
                    indices[index++] = top;
                    indices[index++] = top;
                    indices[index++] = bottom - 1;
                    indices[index++] = bottom;
                }
                previous = top;
            }
        }
        return new Surface(positions, normals, colors, indices);
    }

    internal sealed record Surface(Vector3[] Positions, Vector3[] Normals, Color[] Colors, int[] Indices)
    {
        public ArrayMesh Upload(Material material)
        {
            var arrays = new Godot.Collections.Array();
            arrays.Resize((int)Mesh.ArrayType.Max);
            arrays[(int)Mesh.ArrayType.Vertex] = Positions;
            arrays[(int)Mesh.ArrayType.Normal] = Normals;
            arrays[(int)Mesh.ArrayType.Color] = Colors;
            arrays[(int)Mesh.ArrayType.Index] = Indices;
            var mesh = new ArrayMesh();
            mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
            mesh.SurfaceSetMaterial(0, material);
            return mesh;
        }
    }
}
