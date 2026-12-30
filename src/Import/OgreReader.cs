using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using System.Text;
using System.Xml;
using static RevSculta.MeshReader;

namespace RevSculta;

/// <summary>OGRE 1.x geometry, both MeshSerializer chunks and OgreXMLConverter files.</summary>
internal sealed class OgreReader
{
    private sealed class Submesh(string material)
    {
        public readonly string Material = material;
        public List<Vector3>? Vertices;
        public readonly List<int> Indices = [];
        public int Operation = 4;
    }

    private readonly Model model = new();
    private readonly Dictionary<int, string> names = [];
    private readonly List<Submesh> meshes = [];
    private List<Vector3>? shared;
    private int vertexCount, indexCount;
    private bool animated;

    private Submesh AddMesh(string material)
    {
        if (meshes.Count >= MaxParts) throw Error("Too many submeshes.");
        var mesh = new Submesh(material);
        meshes.Add(mesh);
        return mesh;
    }

    private static InvalidDataException Error(string message) => new($"OGRE · {message}");
    private static void Check(bool ok)
    {
        if (!ok) throw Error("Incomplete or invalid mesh data.");
    }

    private Model Finish()
    {
        int remaining = MaxIndices;
        bool skipped = false;
        for (int i = 0; i < meshes.Count; i++)
        {
            var mesh = meshes[i];
            if (mesh.Operation is < 4 or > 6) { skipped = true; continue; }
            var points = mesh.Vertices ?? shared ?? throw Error("The vertex list is missing.");
            string name = names.GetValueOrDefault(i, mesh.Material);
            if (string.IsNullOrWhiteSpace(name)) name = $"Teil_{i + 1}";
            var surface = new Surface(name, points);
            surface.Part.Group = mesh.Material;
            var indices = mesh.Indices;
            int count = indices.Count == 0 ? points.Count : indices.Count;
            int At(int n) => indices.Count == 0 ? n : indices[n];
            int step = mesh.Operation == 4 ? 3 : 1;
            if (step == 3) Check(count % 3 == 0);
            for (int j = 0; j + 2 < count; j += step)
            {
                if ((remaining -= 3) < 0) throw Error("Too many triangles.");
                int a = At(mesh.Operation == 6 ? 0 : j), b = At(j + 1), c = At(j + 2);
                if (mesh.Operation == 5 && (j & 1) != 0) (a, b) = (b, a);
                surface.Add(a, b, c);
            }
            if (surface.Part.Indices.Count != 0) model.Parts.Add(surface.Part);
        }
        if (model.Parts.Count == 0) throw Error("No triangular faces found.");
        if (skipped) model.Warnings.Add("OGRE submeshes without triangles were skipped.");
        if (animated) model.Warnings.Add("Only the base OGRE geometry was imported. Animations and skeletons were skipped.");
        return model;
    }

    public static Model Xml(Stream stream)
    {
        var data = new OgreReader();
        using var xml = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = 512L * 1024 * 1024
        });
        try { data.ReadXml(xml); }
        catch (XmlException ex)
        {
            throw Error(ex.LineNumber > 0
                ? $"XML error on line {ex.LineNumber}."
                : "Invalid XML file. Document type declarations (DTDs) are unsupported.");
        }
        return data.Finish();
    }

    private void ReadXml(XmlReader xml)
    {
        Submesh? current = null;
        List<Vector3>? points = null;
        int geometryDepth = -1, expected = -1, faces = -1;
        int Number(string key) => int.TryParse(xml[key], NumberStyles.Integer, CultureInfo.InvariantCulture, out int n)
            && n >= 0 ? n : throw Error($"Invalid XML index '{key}'.");
        float Position(string key) => float.TryParse(xml[key], NumberStyles.Float, CultureInfo.InvariantCulture, out float value)
            && float.IsFinite(value) ? value : throw Error($"Invalid coordinate '{key}'.");
        while (xml.Read())
        {
            if (xml.NodeType == XmlNodeType.Comment) { Comment(model, xml.Value); continue; }
            if (xml.NodeType == XmlNodeType.EndElement)
            {
                if (xml.Depth == geometryDepth)
                {
                    if (expected >= 0) Check(points?.Count == expected);
                    geometryDepth = -1;
                    points = null;
                }
                if (xml.Name == "submesh")
                {
                    if (current is { Operation: > 0 } && faces >= 0)
                    {
                        int count = current.Operation == 4 ? current.Indices.Count / 3 : Math.Max(0, current.Indices.Count - 2);
                        Check(faces == count);
                    }
                    current = null;
                }
                continue;
            }
            if (xml.NodeType != XmlNodeType.Element) continue;
            Check(xml.Depth < 64);
            if (xml.Depth == 0 && xml.Name != "mesh") throw Error("The XML root element must be <mesh>.");
            switch (xml.Name)
            {
                case "sharedgeometry":
                case "geometry":
                    Check(points == null && !xml.IsEmptyElement);
                    points = [];
                    if (xml.Name == "sharedgeometry") shared = points;
                    else (current ?? throw Error("Geometry has no associated submesh.")).Vertices = points;
                    expected = xml["vertexcount"] == null ? -1 : Number("vertexcount");
                    geometryDepth = xml.Depth;
                    break;
                case "position" when points != null:
                    Check(++vertexCount <= MaxVertices);
                    points.Add(new Vector3(Position("x"), Position("y"), Position("z")));
                    break;
                case "submesh":
                    Check(current == null);
                    faces = -1;
                    current = AddMesh(xml["material"] ?? "");
                    current.Operation = xml["operationtype"] switch
                    {
                        null or "triangle_list" => 4, "triangle_strip" => 5, "triangle_fan" => 6, _ => 0
                    };
                    if (xml.IsEmptyElement) current = null;
                    break;
                case "faces" when current != null && xml["count"] != null:
                    faces = Number("count");
                    break;
                case "face" when current is { Operation: > 0 }:
                    var indices = current.Indices;
                    bool triple = current.Operation == 4 || indices.Count == 0;
                    Check((indexCount += triple ? 3 : 1) <= MaxIndices);
                    indices.Add(Number("v1"));
                    if (triple)
                    {
                        indices.Add(Number("v2"));
                        indices.Add(Number("v3"));
                    }
                    break;
                case "submeshname":
                    Check(names.Count < MaxParts);
                    names[Number("index")] = xml["name"] ?? "";
                    break;
                case "skeletonlink" or "animations":
                    animated = true;
                    break;
            }
        }
    }

    // Every binary chunk length includes the six-byte header. Slicing limits each
    // reader to its parent, including index streams and interleaved attributes.
    private ref struct Cursor(ReadOnlySpan<byte> buffer)
    {
        public ReadOnlySpan<byte> Data = buffer;
        public ReadOnlySpan<byte> Take(int length)
        {
            Check(length >= 0 && length <= Data.Length);
            var result = Data[..length];
            Data = Data[length..];
            return result;
        }
        public ushort Short() => BinaryPrimitives.ReadUInt16LittleEndian(Take(2));
        public int Int() => BinaryPrimitives.ReadInt32LittleEndian(Take(4));
        public bool Flag() => Take(1)[0] != 0;
        public string Line()
        {
            int length = Data.IndexOf((byte)'\n');
            Check(length is >= 0 and < 65536);
            return Encoding.UTF8.GetString(Take(length + 1)[..length]).TrimEnd('\r');
        }
        public bool Next(out ushort id, out Cursor child)
        {
            if (Data.IsEmpty) { id = 0; child = default; return false; }
            id = Short();
            int length = Int();
            Check(length >= 6);
            child = new Cursor(Take(length - 6));
            return true;
        }
    }

    public static Model Binary(Stream stream)
    {
        var data = new OgreReader();
        byte[] bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        var source = new Cursor(bytes);
        Check(source.Short() == 0x1000);
        string version = source.Line();
        if (!version.StartsWith("[MeshSerializer_v1.", StringComparison.Ordinal))
            throw Error("Unsupported serializer. Export the model as OGRE 1.x or OGRE XML.");
        Check(source.Next(out var id, out var mesh) && id == 0x3000);
        data.animated = mesh.Flag();
        while (mesh.Next(out var type, out var child))
        {
            switch (type)
            {
                case 0x5000: data.shared = data.Geometry(child); break;
                case 0x4000: data.SubmeshData(child); break;
                case 0xA000:
                    while (child.Next(out var item, out var row))
                        if (item == 0xA100) data.names[row.Short()] = row.Line();
                    break;
                case 0x6000 or 0xD000: data.animated = true; break;
            }
        }
        return data.Finish();
    }

    private void SubmeshData(Cursor cursor)
    {
        var mesh = AddMesh(cursor.Line());
        bool usesShared = cursor.Flag();
        int count = cursor.Int();
        Check(count >= 0 && count <= MaxIndices - indexCount);
        indexCount += count;
        bool wide = cursor.Flag();
        Check(count * (wide ? 4 : 2) <= cursor.Data.Length);
        for (int i = 0; i < count; i++) mesh.Indices.Add(wide ? cursor.Int() : cursor.Short());
        while (cursor.Next(out var type, out var child))
        {
            if (type == 0x5000) mesh.Vertices = Geometry(child);
            else if (type == 0x4010) mesh.Operation = child.Short();
        }
        Check(usesShared == (mesh.Vertices == null));
    }

    private List<Vector3> Geometry(Cursor cursor)
    {
        int count = cursor.Int();
        Check(count >= 0 && count <= MaxVertices - vertexCount);
        vertexCount += count;
        int source = -1, format = -1, offset = -1;
        while (cursor.Next(out var type, out var child))
        {
            if (type == 0x5100)
            {
                while (child.Next(out var field, out var element))
                {
                    if (field != 0x5110) continue;
                    int binding = element.Short(), dataType = element.Short(), semantic = element.Short();
                    if (semantic != 1) continue; // VES_POSITION
                    source = binding;
                    format = dataType;
                    offset = element.Short();
                }
            }
            if (type != 0x5200 || child.Short() != source) continue;
            int stride = child.Short();
            int width = format switch
            {
                2 or 3 => 4, 38 or 39 => 2,
                _ => throw Error("Unsupported vertex encoding. Use FLOAT3 or OGRE XML.")
            };
            Check(offset + 3 * width <= stride);
            Check(child.Next(out var code, out var raw) && code == 0x5210);
            Check((long)count * stride <= raw.Data.Length);
            var points = new List<Vector3>(count);
            float Value(ReadOnlySpan<byte> point) => width == 4
                ? BinaryPrimitives.ReadSingleLittleEndian(point)
                : (float)BinaryPrimitives.ReadHalfLittleEndian(point);
            for (int i = 0; i < count; i++)
            {
                var point = raw.Take(stride)[offset..];
                points.Add(new Vector3(Value(point), Value(point[width..]), Value(point[(2 * width)..])));
            }
            return points;
        }
        throw Error("No position buffer found. Export the model as OGRE XML.");
    }
}
