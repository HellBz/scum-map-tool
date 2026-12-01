using System.Buffers.Binary;
using System.Numerics;
using System.Text.Json;

namespace ScumStudio.Tests.Assets;

/// <summary>
/// Minimal glTF 2.0 reader for tests (System.Text.Json only): enough to read positions, normals and indices of every primitive
/// and the root nodes' meshes and transforms from a <c>.gltf</c> + single <c>.bin</c> (our exporter's output and UE Viewer/umodel exports).
/// </summary>
internal sealed class GltfReader
{
    private readonly JsonElement _root;
    private readonly byte[] _bin;

    private GltfReader(JsonElement root, byte[] bin)
    {
        _root = root;
        _bin = bin;
        Version = root.GetProperty("asset").GetProperty("version").GetString() ?? string.Empty;
        BufferLength = root.GetProperty("buffers")[0].GetProperty("byteLength").GetInt32();
        var meshes = new List<IReadOnlyList<Primitive>>();
        foreach (var mesh in root.GetProperty("meshes").EnumerateArray())
        {
            var prims = new List<Primitive>();
            foreach (var p in mesh.GetProperty("primitives").EnumerateArray())
            {
                var attrs = p.GetProperty("attributes");
                prims.Add(new Primitive(
                    attrs.GetProperty("POSITION").GetInt32(),
                    attrs.TryGetProperty("NORMAL", out var n) ? n.GetInt32() : null,
                    p.GetProperty("indices").GetInt32(),
                    p.TryGetProperty("material", out var m) ? m.GetInt32() : null));
            }

            meshes.Add(prims);
        }

        MeshPrimitives = meshes;
        Primitives = meshes.SelectMany(m => m).ToList();
        Nodes = root.TryGetProperty("nodes", out var nodes)
            ? nodes.EnumerateArray().Select(n => new Node(
                n.TryGetProperty("name", out var name) ? name.GetString() ?? string.Empty : string.Empty,
                n.GetProperty("mesh").GetInt32(),
                n.TryGetProperty("translation", out var t) ? new Vector3(t[0].GetSingle(), t[1].GetSingle(), t[2].GetSingle()) : Vector3.Zero,
                n.TryGetProperty("rotation", out var r) ? new Quaternion(r[0].GetSingle(), r[1].GetSingle(), r[2].GetSingle(), r[3].GetSingle()) : Quaternion.Identity,
                n.TryGetProperty("scale", out var s) ? new Vector3(s[0].GetSingle(), s[1].GetSingle(), s[2].GetSingle()) : Vector3.One)).ToList()
            : [];
        MaterialNames = root.TryGetProperty("materials", out var mats)
            ? mats.EnumerateArray().Select(x => x.TryGetProperty("name", out var nm) ? nm.GetString() ?? string.Empty : string.Empty).ToList()
            : [];
    }

    public string Version { get; }

    public int BufferLength { get; }

    public IReadOnlyList<Primitive> Primitives { get; }

    /// <summary>The primitives of each mesh.</summary>
    public IReadOnlyList<IReadOnlyList<Primitive>> MeshPrimitives { get; }

    /// <summary>The nodes (this exporter writes root nodes only).</summary>
    public IReadOnlyList<Node> Nodes { get; }

    public IReadOnlyList<string> MaterialNames { get; }

    public static GltfReader Parse(byte[] json, byte[] bin)
    {
        using var doc = JsonDocument.Parse(json);
        return new GltfReader(doc.RootElement.Clone(), bin);
    }

    public static GltfReader Load(string gltfPath)
    {
        using var doc = JsonDocument.Parse(File.ReadAllBytes(gltfPath));
        var uri = doc.RootElement.GetProperty("buffers")[0].GetProperty("uri").GetString()!;
        var bin = File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(gltfPath)!, Uri.UnescapeDataString(uri)));
        return new GltfReader(doc.RootElement.Clone(), bin);
    }

    public int Count(int accessor) => Accessor(accessor).GetProperty("count").GetInt32();

    public int IndexComponentType(int accessor) => Accessor(accessor).GetProperty("componentType").GetInt32();

    public (Vector3 Min, Vector3 Max) AccessorBounds(int accessor)
    {
        var a = Accessor(accessor);
        return (Vec(a.GetProperty("min")), Vec(a.GetProperty("max")));

        static Vector3 Vec(JsonElement e) => new(e[0].GetSingle(), e[1].GetSingle(), e[2].GetSingle());
    }

    public Vector3[] ReadVec3(int accessor)
    {
        var (start, stride, count) = View(accessor, 12);
        var data = _bin.AsSpan(start);
        var result = new Vector3[count];
        for (var i = 0; i < count; i++)
        {
            var s = data.Slice(i * stride, 12);
            result[i] = new Vector3(
                BinaryPrimitives.ReadSingleLittleEndian(s),
                BinaryPrimitives.ReadSingleLittleEndian(s[4..]),
                BinaryPrimitives.ReadSingleLittleEndian(s[8..]));
        }

        return result;
    }

    public uint[] ReadIndices(int accessor)
    {
        var type = IndexComponentType(accessor);
        var size = type switch { 5121 => 1, 5123 => 2, 5125 => 4, _ => throw new InvalidDataException($"Index type {type}.") };
        var (start, stride, count) = View(accessor, size);
        var data = _bin.AsSpan(start);
        var result = new uint[count];
        for (var i = 0; i < count; i++)
        {
            var s = data[(i * stride)..];
            result[i] = size switch
            {
                1 => s[0],
                2 => BinaryPrimitives.ReadUInt16LittleEndian(s),
                _ => BinaryPrimitives.ReadUInt32LittleEndian(s),
            };
        }

        return result;
    }

    private JsonElement Accessor(int index) => _root.GetProperty("accessors")[index];

    private (int Start, int Stride, int Count) View(int accessor, int elementSize)
    {
        var a = Accessor(accessor);
        var view = _root.GetProperty("bufferViews")[a.GetProperty("bufferView").GetInt32()];
        var viewOffset = view.TryGetProperty("byteOffset", out var vo) ? vo.GetInt32() : 0;
        var viewLength = view.GetProperty("byteLength").GetInt32();
        var accessorOffset = a.TryGetProperty("byteOffset", out var ao) ? ao.GetInt32() : 0;
        var stride = view.TryGetProperty("byteStride", out var bs) ? bs.GetInt32() : elementSize;
        var count = a.GetProperty("count").GetInt32();
        if (viewOffset + viewLength > _bin.Length || accessorOffset + (count - 1L) * stride + elementSize > viewLength)
        {
            throw new InvalidDataException($"Accessor {accessor} exceeds its buffer view.");
        }

        return (viewOffset + accessorOffset, stride, count);
    }

    /// <summary>A node's vertices placed by its transform, in the file's units and axes.</summary>
    public IEnumerable<Vector3> WorldPositions(Node node) =>
        MeshPrimitives[node.Mesh].Select(p => p.Position).Distinct().SelectMany(ReadVec3).Select(v => Vector3.Transform(v, node.Matrix));

    internal readonly record struct Primitive(int Position, int? Normal, int Indices, int? Material);

    internal readonly record struct Node(string Name, int Mesh, Vector3 Translation, Quaternion Rotation, Vector3 Scale)
    {
        /// <summary>glTF's T * R * S in System.Numerics' row-vector form.</summary>
        public Matrix4x4 Matrix => Matrix4x4.CreateScale(Scale) * Matrix4x4.CreateFromQuaternion(Rotation) * Matrix4x4.CreateTranslation(Translation);
    }
}
