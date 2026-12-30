using System.Globalization;
using System.IO;
using System.Numerics;
using System.Text;

namespace RevSculta;

/// <summary>Sniff the file format. Several unrelated formats use the extension .mesh.</summary>
internal static class MeshReader
{
    internal const int MaxVertices = 16_000_000;
    internal const int MaxIndices = 33_000_000;
    internal const int MaxParts = 4096;

    public static Model Read(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > 512L * 1024 * 1024)
            throw new InvalidDataException("The MESH file exceeds the 512 MiB limit.");
        Span<byte> start = stackalloc byte[4];
        stream.ReadExactly(start[..(int)Math.Min(stream.Length, start.Length)]);
        stream.Position = 0;
        if (stream.Length >= 2 && start[0] == 0 && start[1] == 16)
            return OgreReader.Binary(stream);
        if (stream.Length >= 2 && start[0] == 16 && start[1] == 0)
            throw new InvalidDataException("Big-endian OGRE files are unsupported. Export the model as OGRE XML.");

        using var text = new StreamReader(stream, Encoding.UTF8, true, leaveOpen: true);
        while (text.Peek() >= 0 && char.IsWhiteSpace((char)text.Peek())) text.Read();
        if (text.Peek() == '<')
        {
            stream.Position = 0;
            return OgreReader.Xml(stream);
        }
        if (text.Peek() is 'M' or 'm' or '#' or 'D' or 'd' or 'V' or 'v')
            return Medit(text, Path.GetFileNameWithoutExtension(path));
        throw UnknownFormat();
    }

    private static InvalidDataException UnknownFormat() => new(
        "Unknown .mesh format. RevSculta supports Medit text files and OGRE 1.x or XML files. " +
        "For other game or application formats, export the model as GLB or OBJ first.");

    internal static void Comment(Model model, string raw)
    {
        if (model.Comments.Count >= 1000) return;
        var value = raw.Trim().ReplaceLineEndings(" ");
        if (value.Length != 0) model.Comments.Add(value[..Math.Min(value.Length, 256)]);
    }

    /// <summary>References are local to the source vertex buffer. Copy only used vertices.</summary>
    internal sealed class Surface(string name, List<Vector3> vertices)
    {
        private readonly Dictionary<int, int> map = [];
        public Part Part { get; } = new(name);
        private int Local(int index)
        {
            if ((uint)index >= (uint)vertices.Count)
                throw new InvalidDataException("The MESH file contains an invalid vertex index.");
            if (map.TryGetValue(index, out var local)) return local;
            local = Part.Vertices.Count;
            Part.Vertices.Add(vertices[index]);
            map.Add(index, local);
            return local;
        }
        public void Add(int a, int b, int c)
        {
            Part.Indices.Add(Local(a));
            Part.Indices.Add(Local(b));
            Part.Indices.Add(Local(c));
        }
    }

    private static IEnumerable<string> Tokens(StreamReader input, Model model)
    {
        while (input.ReadLine() is { } line)
        {
            if (line.Length > 1_048_576 || line.Contains('\0')) throw UnknownFormat();
            int hash = line.IndexOf('#');
            if (hash >= 0)
            {
                Comment(model, line[(hash + 1)..]);
                line = line[..hash];
            }
            foreach (var token in line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                yield return token;
        }
    }

    private static Model Medit(StreamReader reader, string name)
    {
        var result = new Model();
        using var tokens = Tokens(reader, result).GetEnumerator();
        var vertices = new List<Vector3>();
        var surfaces = new Dictionary<int, Surface>();
        var cells = new List<(int A, int B, int C, int D, int Ref)>();
        int dimension = 3, triangles = 0;
        bool header = false;
        string Next() => tokens.MoveNext() ? tokens.Current : throw new InvalidDataException("Incomplete Medit file.");
        int Integer() => int.TryParse(Next(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)
            ? n : throw new InvalidDataException("Invalid integer in the Medit file.");
        int Count(int max)
        {
            int n = Integer();
            return n >= 0 && n <= max ? n : throw new InvalidDataException("The Medit element count is invalid or too large.");
        }
        float Coordinate() => float.TryParse(Next(), NumberStyles.Float, CultureInfo.InvariantCulture, out var x) && Math.Abs(x) <= 1e15f
            ? x : throw new InvalidDataException("Invalid coordinate in the Medit file.");
        int Vertex()
        {
            int i = Integer();
            if (i <= 0 || i > vertices.Count) throw new InvalidDataException($"Invalid Medit vertex index {i}.");
            return i - 1;
        }
        Surface Group(int reference)
        {
            if (surfaces.TryGetValue(reference, out var surface)) return surface;
            if (surfaces.Count >= MaxParts) throw new InvalidDataException("Too many Medit reference groups.");
            surface = new Surface($"{name}_Ref_{reference}", vertices);
            surface.Part.Group = $"Ref_{reference}";
            return surfaces[reference] = surface;
        }

        while (tokens.MoveNext())
        {
            string key = tokens.Current.ToLowerInvariant();
            if (!header && key is not ("meshversionformatted" or "dimension" or "vertices")) throw UnknownFormat();
            header = true;
            if (key == "end") break;
            switch (key)
            {
                case "meshversionformatted":
                    Integer();
                    break;
                case "dimension":
                    dimension = Integer();
                    if (dimension is not (2 or 3)) throw new InvalidDataException("The Medit dimension must be 2 or 3.");
                    break;
                case "vertices":
                    for (int i = Count(MaxVertices - vertices.Count); i > 0; i--)
                    {
                        vertices.Add(new Vector3(Coordinate(), Coordinate(), dimension == 3 ? Coordinate() : 0));
                        Integer(); // Vertex reference, distinct from the face reference.
                    }
                    break;
                case "triangles":
                case "quadrilaterals":
                    bool quad = key == "quadrilaterals";
                    for (int i = Count((MaxIndices / 3 - triangles) / (quad ? 2 : 1)); i > 0; i--)
                    {
                        int a = Vertex(), b = Vertex(), c = Vertex(), d = quad ? Vertex() : -1;
                        var group = Group(Integer());
                        group.Add(a, b, c);
                        if (quad) group.Add(a, c, d);
                        triangles += quad ? 2 : 1;
                    }
                    break;
                case "tetrahedra":
                case "tetrahedrons":
                    for (int i = Count(1_250_000 - cells.Count); i > 0; i--)
                        cells.Add((Vertex(), Vertex(), Vertex(), Vertex(), Integer()));
                    break;
                default:
                    int fields = key switch
                    {
                        "corners" or "requiredvertices" or "requirededges" or "requiredtriangles" or
                            "requiredquadrilaterals" or "ridges" => 1,
                        "normalatvertices" or "tangentatedges" => 2,
                        "edges" or "normalattrianglevertices" or "normalatquadrilateralvertices" or
                            "tangentatedgevertices" => 3,
                        "normals" or "tangents" => dimension,
                        _ => throw new InvalidDataException($"Unsupported Medit section '{key[..Math.Min(64, key.Length)]}'. Export the model as a triangle mesh.")
                    };
                    for (int i = Count(MaxIndices) * fields; i > 0; i--) Next();
                    break;
            }
        }

        if (!header) throw UnknownFormat();
        if (triangles == 0 && cells.Count != 0)
        {
            foreach (var volume in cells.GroupBy(cell => cell.Ref))
            {
                var group = Group(volume.Key);
                // Neighbouring cells share a face. Its vertex order is irrelevant to the key.
                var boundary = new Dictionary<(int, int, int), (int, int, int)>();
                void Face(int a, int b, int c, int opposite)
                {
                    int x = a, y = b, z = c;
                    if (x > y) (x, y) = (y, x);
                    if (y > z) (y, z) = (z, y);
                    if (x > y) (x, y) = (y, x);
                    if (boundary.Remove((x, y, z))) return;
                    var normal = Vector3.Cross(vertices[b] - vertices[a], vertices[c] - vertices[a]);
                    var delta = vertices[opposite] - vertices[a];
                    bool inward = (double)normal.X * delta.X + (double)normal.Y * delta.Y + (double)normal.Z * delta.Z > 0;
                    boundary.Add((x, y, z), inward ? (a, c, b) : (a, b, c));
                }
                foreach (var (a, b, c, d, _) in volume)
                {
                    Face(a, b, c, d);
                    Face(a, b, d, c);
                    Face(a, c, d, b);
                    Face(b, c, d, a);
                }
                if ((triangles += boundary.Count) > MaxIndices / 3)
                    throw new InvalidDataException("Too many triangles on the Medit volume boundaries.");
                foreach (var (a, b, c) in boundary.Values) group.Add(a, b, c);
            }
            result.Warnings.Add("RevSculta extracted the outer surface of the tetrahedra for each Medit volume reference.");
        }
        else if (cells.Count != 0)
            result.Warnings.Add("RevSculta imported the specified Medit surfaces and skipped the interior tetrahedra.");
        result.Parts.AddRange(surfaces.Values.Select(group => group.Part).Where(part => part.Indices.Count > 0));
        if (result.Parts.Count == 0) throw new InvalidDataException("The Medit file contains no triangles, quadrilaterals, or tetrahedra.");
        return result;
    }
}

