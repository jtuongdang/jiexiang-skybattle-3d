using System.Buffers.Binary;
using System.Text.Json;
using SkyBattle3D.Rockets;

namespace SkyBattle3D.Api.Data;

/// <summary>Validates the static, self-contained subset used by both the game and the Admin preview.</summary>
internal static class GlbUploadValidator
{
    private const int JsonChunk = 0x4E4F534A;
    private const int BinaryChunk = 0x004E4942;
    private const int MaxTriangles = 75_000;

    public static void Validate(byte[] data)
    {
        try
        {
            ValidateContainer(data);
        }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException or
            FormatException or ArgumentOutOfRangeException or OverflowException or IndexOutOfRangeException)
        {
            throw new InvalidDataException("Cấu trúc GLB không hợp lệ.", error);
        }
    }

    private static void ValidateContainer(byte[] data)
    {
        if (data.Length < 32 || data.Length > RocketCatalog.MaxModelBytes ||
            !data.AsSpan(0, 4).SequenceEqual("glTF"u8) || ReadInt(data, 4) != 2 || ReadInt(data, 8) != data.Length)
            throw new InvalidDataException("Chỉ chấp nhận GLB 2.0 hợp lệ tối đa 4 MB.");

        int jsonSize = ReadInt(data, 12);
        if (jsonSize < 4 || jsonSize > 512 * 1024 || jsonSize % 4 != 0 || jsonSize + 28 > data.Length ||
            ReadInt(data, 16) != JsonChunk)
            throw new InvalidDataException("Chunk JSON của GLB không hợp lệ.");

        int binaryStart = jsonSize + 28;
        int binarySize = ReadInt(data, binaryStart - 8);
        if (binarySize != data.Length - binaryStart || binarySize % 4 != 0 || ReadInt(data, binaryStart - 4) != BinaryChunk)
            throw new InvalidDataException("GLB phải chứa một buffer dữ liệu nhúng.");

        using var doc = JsonDocument.Parse(data.AsMemory(20, jsonSize), new JsonDocumentOptions { MaxDepth = 48 });
        JsonElement root = doc.RootElement;
        InspectProperties(root);
        if (root.GetProperty("asset").GetProperty("version").GetString() != "2.0")
            throw new InvalidDataException("Phải dùng glTF 2.0.");

        // Static props need no skinning, cameras, animation, or compressed decoder dependencies.
        foreach (string kind in new[] { "animations", "skins", "cameras" })
            if (root.TryGetProperty(kind, out JsonElement arr) && arr.GetArrayLength() > 0)
                throw new InvalidDataException("Mô hình rocket cần là mesh tĩnh.");
        foreach (string kind in new[] { "extensionsUsed", "extensionsRequired" })
            if (root.TryGetProperty(kind, out JsonElement extensions))
                foreach (JsonElement extension in extensions.EnumerateArray())
                    if (extension.GetString() != "KHR_materials_emissive_strength")
                        throw new InvalidDataException("GLB dùng phần mở rộng không được hỗ trợ.");

        JsonElement buffers = root.GetProperty("buffers");
        if (buffers.GetArrayLength() != 1) throw new InvalidDataException("GLB chỉ được dùng một buffer.");
        int bufferSize = Int(buffers[0], "byteLength");
        if (bufferSize < 1 || bufferSize > binarySize || binarySize - bufferSize > 3)
            throw new InvalidDataException("Buffer GLB khai báo sai kích thước.");

        JsonElement views = root.GetProperty("bufferViews");
        if (views.GetArrayLength() > 768) throw new InvalidDataException("GLB có quá nhiều buffer view.");
        foreach (JsonElement view in views.EnumerateArray())
        {
            int offset = Int(view, "byteOffset", 0);
            int length = Int(view, "byteLength");
            if (Int(view, "buffer") != 0 || offset < 0 || length < 1 || (long)offset + length > bufferSize)
                throw new InvalidDataException("Buffer view nằm ngoài dữ liệu GLB.");
        }

        JsonElement accessors = root.GetProperty("accessors");
        if (accessors.GetArrayLength() > 768) throw new InvalidDataException("GLB có quá nhiều accessor.");
        foreach (JsonElement accessor in accessors.EnumerateArray()) ValidateAccessor(accessor, views);

        JsonElement meshes = root.GetProperty("meshes");
        if (meshes.GetArrayLength() is < 1 or > 48) throw new InvalidDataException("GLB hỗ trợ từ 1 đến 48 nhóm mesh.");
        int[] meshTriangles = new int[meshes.GetArrayLength()];
        int primitives = 0;
        for (int mesh = 0; mesh < meshTriangles.Length; mesh++)
        {
            foreach (JsonElement primitive in meshes[mesh].GetProperty("primitives").EnumerateArray())
            {
                if (++primitives > 64 || Int(primitive, "mode", 4) != 4 || primitive.TryGetProperty("targets", out _))
                    throw new InvalidDataException("GLB chỉ hỗ trợ tối đa 64 primitive dạng tam giác tĩnh.");
                int pos = Int(primitive.GetProperty("attributes"), "POSITION");
                int count = Int(accessors[Int(primitive, "indices", pos)], "count");
                if (count % 3 != 0) throw new InvalidDataException("Số chỉ mục tam giác không hợp lệ.");
                meshTriangles[mesh] = checked(meshTriangles[mesh] + count / 3);
            }
        }

        JsonElement nodes = root.GetProperty("nodes");
        if (nodes.GetArrayLength() is < 1 or > 96) throw new InvalidDataException("GLB hỗ trợ tối đa 96 node.");
        int[] parentCounts = new int[nodes.GetArrayLength()];
        int triangles = 0;
        foreach (JsonElement node in nodes.EnumerateArray())
        {
            int mesh = Int(node, "mesh", -1);
            if (mesh >= meshes.GetArrayLength() || mesh < -1) throw new InvalidDataException("Node tham chiếu mesh không hợp lệ.");
            if (mesh >= 0) triangles = checked(triangles + meshTriangles[mesh]);
            if (!node.TryGetProperty("children", out JsonElement children)) continue;
            foreach (JsonElement child in children.EnumerateArray())
                if (++parentCounts[child.GetInt32()] > 1) throw new InvalidDataException("Node GLB có nhiều node cha.");
        }
        if (triangles is < 1 or > MaxTriangles) throw new InvalidDataException($"GLB hỗ trợ tối đa {MaxTriangles} tam giác.");
        var visited = new bool[parentCounts.Length];
        for (int i = 0; i < parentCounts.Length; i++)
            if (parentCounts[i] == 0) Visit(nodes, i, visited, 0);
        if (visited.Any(item => !item)) throw new InvalidDataException("Cây node của GLB có vòng lặp.");

        JsonElement scenes = root.GetProperty("scenes");
        JsonElement roots = scenes[Int(root, "scene", 0)].GetProperty("nodes");
        var rootIds = new HashSet<int>();
        foreach (JsonElement index in roots.EnumerateArray())
            if (!rootIds.Add(index.GetInt32()) || parentCounts[index.GetInt32()] != 0)
                throw new InvalidDataException("Scene GLB chứa node gốc không hợp lệ.");

        if (root.TryGetProperty("images", out JsonElement images))
        {
            if (images.GetArrayLength() > 4) throw new InvalidDataException("GLB hỗ trợ tối đa 4 texture nhúng.");
            foreach (JsonElement image in images.EnumerateArray())
            {
                JsonElement view = views[Int(image, "bufferView")];
                var bytes = data.AsSpan(binaryStart + Int(view, "byteOffset", 0), Int(view, "byteLength"));
                (int width, int height) = image.GetProperty("mimeType").GetString() switch
                {
                    "image/png" => PngDimensions(bytes),
                    "image/jpeg" => JpegDimensions(bytes),
                    _ => (0, 0)
                };
                if (width is < 1 or > 2048 || height is < 1 or > 2048)
                    throw new InvalidDataException("Texture nhúng phải là PNG hoặc JPEG, tối đa 2048 × 2048.");
            }
        }
    }

    private static void ValidateAccessor(JsonElement accessor, JsonElement views)
    {
        if (accessor.TryGetProperty("sparse", out _)) throw new InvalidDataException("GLB không hỗ trợ sparse accessor.");
        JsonElement view = views[Int(accessor, "bufferView")];
        int components = accessor.GetProperty("type").GetString() switch { "SCALAR" => 1, "VEC2" => 2, "VEC3" => 3, "VEC4" => 4, _ => 0 };
        int componentSize = Int(accessor, "componentType") switch { 5120 or 5121 => 1, 5122 or 5123 => 2, 5125 or 5126 => 4, _ => 0 };
        int elementSize = components * componentSize;
        int count = Int(accessor, "count");
        int offset = Int(accessor, "byteOffset", 0);
        int stride = Int(view, "byteStride", elementSize);
        if (elementSize == 0 || count is < 1 or > MaxTriangles * 3 || offset < 0 ||
            stride < elementSize || stride > 252 || (long)offset + (long)(count - 1) * stride + elementSize > Int(view, "byteLength"))
            throw new InvalidDataException("Accessor GLB nằm ngoài dữ liệu hoặc vượt giới hạn.");
    }

    private static void InspectProperties(JsonElement item)
    {
        if (item.ValueKind == JsonValueKind.Object)
            foreach (JsonProperty property in item.EnumerateObject())
            {
                if (property.NameEquals("uri")) throw new InvalidDataException("GLB không được tham chiếu URL hoặc đường dẫn ngoài.");
                InspectProperties(property.Value);
            }
        else if (item.ValueKind == JsonValueKind.Array)
            foreach (JsonElement child in item.EnumerateArray()) InspectProperties(child);
    }

    private static void Visit(JsonElement nodes, int index, bool[] visited, int depth)
    {
        if (depth > 24 || visited[index]) throw new InvalidDataException("Cây node GLB quá sâu hoặc có vòng lặp.");
        visited[index] = true;
        if (nodes[index].TryGetProperty("children", out JsonElement children))
            foreach (JsonElement child in children.EnumerateArray()) Visit(nodes, child.GetInt32(), visited, depth + 1);
    }

    private static (int Width, int Height) PngDimensions(ReadOnlySpan<byte> bytes) =>
        bytes.Length >= 24 && bytes[..8].SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) &&
        bytes.Slice(12, 4).SequenceEqual("IHDR"u8)
            ? (BinaryPrimitives.ReadInt32BigEndian(bytes[16..]), BinaryPrimitives.ReadInt32BigEndian(bytes[20..]))
            : (0, 0);

    private static (int Width, int Height) JpegDimensions(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 4 || bytes[0] != 0xff || bytes[1] != 0xd8) return (0, 0);
        int offset = 2;
        while (offset + 4 < bytes.Length && bytes[offset++] == 0xff)
        {
            byte marker = bytes[offset++];
            if (marker is 0xd9 or 0xda) break;
            int length = BinaryPrimitives.ReadUInt16BigEndian(bytes[offset..]);
            if (length < 2 || offset + length > bytes.Length) break;
            if ((marker is 0xc0 or 0xc1 or 0xc2) && length >= 7)
                return (BinaryPrimitives.ReadUInt16BigEndian(bytes[(offset + 5)..]),
                    BinaryPrimitives.ReadUInt16BigEndian(bytes[(offset + 3)..]));
            offset += length;
        }
        return (0, 0);
    }

    private static int Int(JsonElement element, string name, int? fallback = null) =>
        element.TryGetProperty(name, out JsonElement value) ? value.GetInt32()
            : fallback ?? throw new InvalidDataException($"Thiếu thuộc tính GLB: {name}.");

    private static int ReadInt(byte[] bytes, int offset) => BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(offset, 4));
}
