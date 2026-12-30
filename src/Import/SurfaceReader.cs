using System.Globalization;
using System.Numerics;
using System.Text;

namespace RevSculta;

internal static partial class SurfaceReader
{
    const int MaxVertices = 16_000_000, MaxTriangles = 11_000_000, MaxCorners = 4096;
    const int MaxLine = 512 * 1024;
    const string TooLarge = "The model is too large. Split it into multiple files.";

    public static Model Read(string path)
    {
        using var stream = File.OpenRead(path);
        var model = new Model();
        string title = Path.GetFileNameWithoutExtension(path);
        try
        {
            switch (Path.GetExtension(path).ToLowerInvariant())
            {
                case ".obj": ReadObj(stream, model, title); break;
                case ".stl": ReadStl(stream, model, title); break;
                case ".ply": ReadPly(stream, model, title); break;
                case ".off": ReadOff(stream, model, title); break;
                default: throw new InvalidDataException("Unknown mesh format.");
            }
        }
        catch (EndOfStreamException e)
        {
            throw new InvalidDataException("The file ends before the last record is complete.", e);
        }
        if (!model.Parts.Any(p => p.Indices.Count > 0))
            throw new InvalidDataException("The file contains no faces. Convert point clouds to a surface mesh first.");
        return model;
    }

    static void Comment(Model model, string text)
    {
        text = text.Trim();
        if (text.Length != 0 && model.Comments.Count < 1000)
            model.Comments.Add(text[..Math.Min(text.Length, 256)]);
    }

    // Enforce the limit before constructing a string, including on mislabeled binary files.
    static IEnumerable<string> TextLines(Stream stream)
    {
        using var reader = new StreamReader(stream);
        char[] buffer = new char[16384];
        var partial = new StringBuilder();
        int read;
        while ((read = reader.Read(buffer)) > 0)
        {
            int start = 0;
            while (start < read)
            {
                int length = buffer.AsSpan(start, read - start).IndexOfAny('\n', '\r');
                int take = length < 0 ? read - start : length;
                if (take + partial.Length > MaxLine)
                    throw new InvalidDataException("A line of text is too long. Check the file format.");
                if (length < 0) { partial.Append(buffer, start, take); break; }
                if (partial.Length > 0)
                {
                    yield return partial.Append(buffer, start, take).ToString();
                    partial.Clear();
                }
                else if (take > 0) yield return new string(buffer, start, take);
                start += take + 1;
            }
        }
        if (partial.Length > 0) yield return partial.ToString();
    }

    static IEnumerable<string> Lines(Stream stream, Model model)
    {
        var continued = new StringBuilder();
        foreach (var raw in TextLines(stream))
        {
            var line = raw;
            if (line.Length + continued.Length > MaxLine)
                throw new InvalidDataException("A line of text is too long. Check the file format.");
            int cut = line.IndexOf('#');
            if (cut >= 0)
            {
                Comment(model, line[(cut + 1)..]);
                line = line[..cut];
            }
            line = line.Trim();
            if (line.Length == 0) continue;
            if (line.EndsWith('\\'))
            {
                continued.Append(line.AsSpan(0, line.Length - 1)).Append(' ');
                continue;
            }
            if (continued.Length > 0)
            {
                line = continued.Append(line).ToString();
                continued.Clear();
            }
            yield return line;
        }
        if (continued.Length > 0) throw new EndOfStreamException();
    }

    static string[] Words(string line) => line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    static int Integer(ReadOnlySpan<char> text) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int i)
        ? i : throw new InvalidDataException("Invalid integer in the mesh.");

    static float Number(string text) =>
        float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float value) && float.IsFinite(value)
        ? value : throw new InvalidDataException("Invalid coordinate.");

    static Vector3 Point(string[] words, int start)
    {
        if (words.Length < start + 3) throw new InvalidDataException("Each vertex requires three coordinates.");
        return new(Number(words[start]), Number(words[start + 1]), Number(words[start + 2]));
    }

    static Part AddPart(Model model, string name, string group = "")
    {
        if (model.Parts.Count >= 4096) throw new InvalidDataException(TooLarge);
        var part = new Part(name) { Group = group };
        model.Parts.Add(part);
        return part;
    }

    static void ReadObj(Stream stream, Model model, string title)
    {
        List<Vector3> vertices = [];
        // OBJ position indices are global, including across object and material changes.
        Dictionary<(int Object, string Group, string Material), (Part Part, Dictionary<int, int> Map)> sections = [];
        int objectId = 0, triangles = 0, localVertices = 0;
        string obj = "", group = "", material = "";
        bool ignoredMaterials = false;
        var face = new List<int>();
        foreach (var line in Lines(stream, model))
        {
            int separator = line.AsSpan().IndexOfAny(' ', '\t');
            string key = separator < 0 ? line : line[..separator];
            string value = separator < 0 ? "" : line[(separator + 1)..].Trim();
            switch (key)
            {
                case "v":
                    if (vertices.Count >= MaxVertices) throw new InvalidDataException(TooLarge);
                    var fields = Words(value);
                    vertices.Add(Point(fields, 0));
                    ignoredMaterials |= fields.Length >= 6;
                    break;
                case "o":
                    objectId++;
                    obj = value[..Math.Min(value.Length, 256)];
                    group = "";
                    break;
                case "g":
                    group = value is "off" or "default" ? "" : value[..Math.Min(value.Length, 256)];
                    break;
                case "mtllib":
                    ignoredMaterials = true;
                    break;
                case "usemtl":
                    ignoredMaterials = true;
                    material = value is "off" or "(null)" ? "" : value[..Math.Min(value.Length, 256)];
                    break;
                case "f":
                    var id = (objectId, group, material);
                    if (!sections.TryGetValue(id, out var section))
                    {
                        string name = group.Length > 0 ? group : obj.Length > 0 ? obj : title;
                        if (material.Length > 0) name += " · " + material;
                        string hierarchy = group.Length > 0 ? (obj + "/" + group).Trim('/') :
                            material.Length > 0 ? obj : "";
                        section = (AddPart(model, name, hierarchy), new());
                        sections.Add(id, section);
                    }
                    face.Clear();
                    foreach (string token in Words(value))
                    {
                        int slash = token.IndexOf('/');
                        int i = Integer(slash == -1 ? token.AsSpan() : token.AsSpan(0, slash));
                        i = i < 0 ? vertices.Count + i : i - 1;
                        if ((uint)i >= vertices.Count)
                            throw new InvalidDataException("An OBJ face references an unknown vertex.");
                        if (!section.Map.TryGetValue(i, out int index))
                        {
                            if (++localVertices > MaxVertices) throw new InvalidDataException(TooLarge);
                            section.Map.Add(i, index = section.Part.Vertices.Count);
                            section.Part.Vertices.Add(vertices[i]);
                        }
                        face.Add(index);
                    }
                    Polygon(section.Part, face, ref triangles);
                    break;
            }
        }
        if (ignoredMaterials)
            model.Warnings.Add("OBJ material groups remain separate. MTL files, textures, and vertex colors were skipped.");
    }

    static void ReadStl(Stream stream, Model model, string title)
    {
        // A binary STL header can also start with "solid". Check the declared byte count first.
        if (stream.Length >= 84)
        {
            stream.Position = 80;
            using var reader = new BinaryReader(stream, Encoding.ASCII, leaveOpen: true);
            uint count = reader.ReadUInt32();
            long expected = 84L + 50L * count;
            if (count > 0 && expected <= stream.Length)
            {
                if (count > MaxTriangles) throw new InvalidDataException(TooLarge);
                var part = AddPart(model, title);
                part.Indices.Capacity = part.Vertices.Capacity = (int)count * 3;
                for (int i = 0; i < count; i++)
                {
                    reader.ReadUInt64(); // normal
                    reader.ReadUInt32();
                    for (int j = 0; j < 3; j++)
                    {
                        part.Indices.Add(part.Vertices.Count);
                        part.Vertices.Add(new(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()));
                    }
                    reader.ReadUInt16(); // attribute
                }
                if (expected < stream.Length) model.Warnings.Add("Data after the last STL triangle was ignored.");
                return;
            }
            stream.Position = 0;
            if (Array.IndexOf(reader.ReadBytes(84), (byte)0) >= 0)
                throw new InvalidDataException("The binary STL file size does not match the declared triangle count.");
            stream.Position = 0;
        }
        Part? solid = null;
        string name = title;
        int corners = 0, triangles = 0;
        foreach (var line in Lines(stream, model))
        {
            var words = Words(line);
            switch (words[0].ToLowerInvariant())
            {
                case "solid":
                case "endsolid":
                    if (corners != 0) throw new InvalidDataException("Incomplete STL triangle.");
                    solid = null;
                    name = words.Length > 1 ? line[words[0].Length..].Trim() : title;
                    break;
                case "vertex":
                    if (++corners > 3) throw new InvalidDataException("An STL triangle has too many vertices.");
                    solid ??= AddPart(model, name);
                    solid.Indices.Add(solid.Vertices.Count);
                    solid.Vertices.Add(Point(words, 1));
                    break;
                case "endfacet":
                    if (corners != 3) throw new InvalidDataException("Each STL triangle requires three vertices.");
                    if (++triangles > MaxTriangles) throw new InvalidDataException(TooLarge);
                    corners = 0;
                    break;
            }
        }
        if (corners != 0) throw new EndOfStreamException();
    }

    static void ReadOff(Stream stream, Model model, string title)
    {
        using var lines = Lines(stream, model).GetEnumerator();
        string[] Next() => lines.MoveNext() ? Words(lines.Current) : throw new EndOfStreamException();
        var header = Next();
        if (header[0] is not ("OFF" or "COFF" or "NOFF" or "CNOFF"))
            throw new InvalidDataException("Expected a text-based OFF file.");
        var sizes = header.Length == 1 ? Next() : header[1..];
        if (sizes.Length < 2) throw new InvalidDataException("The OFF file is missing the mesh counts.");
        int vertices = Integer(sizes[0]), faces = Integer(sizes[1]), triangles = 0;
        if ((uint)vertices > MaxVertices || (uint)faces > MaxTriangles) throw new InvalidDataException(TooLarge);
        var part = AddPart(model, title);
        for (int i = 0; i < vertices; i++) part.Vertices.Add(Point(Next(), 0));
        var face = new List<int>();
        for (int i = 0; i < faces; i++)
        {
            var fields = Next();
            int count = Integer(fields[0]);
            if (count < 3 || count > MaxCorners || fields.Length <= count)
                throw new InvalidDataException("Invalid OFF face.");
            face.Clear();
            for (int j = 1; j <= count; j++) face.Add(Integer(fields[j]));
            Polygon(part, face, ref triangles);
        }
        while (lines.MoveNext()) { } // trailing comments
    }

    // Project on the dominant plane. A fan is exact for convex polygons only.
    static void Polygon(Part part, List<int> face, ref int triangles)
    {
        if (face.Count > 3 && face[^1] == face[0]) face.RemoveAt(face.Count - 1);
        int n = face.Count;
        if (n is < 3 or > MaxCorners) throw new InvalidDataException("Each face must have 3 to 4096 vertices.");
        if ((triangles += n - 2) > MaxTriangles) throw new InvalidDataException(TooLarge);
        foreach (int i in face)
            if ((uint)i >= part.Vertices.Count) throw new InvalidDataException("Invalid vertex index.");
        void Emit(int a, int b, int c)
        {
            part.Indices.Add(face[a]);
            part.Indices.Add(face[b]);
            part.Indices.Add(face[c]);
        }
        if (n == 3) { Emit(0, 1, 2); return; }
        var origin = part.Vertices[face[0]];
        Vector3 normal = Vector3.Zero;
        for (int i = 1; i < n - 1; i++)
            normal += Vector3.Cross(part.Vertices[face[i]] - origin, part.Vertices[face[i + 1]] - origin);
        var abs = Vector3.Abs(normal);
        int axis = abs.X > abs.Y && abs.X > abs.Z ? 0 : abs.Y > abs.Z ? 1 : 2;
        int u = (axis + 1) % 3, v = (axis + 2) % 3;
        double winding = normal[axis] < 0 ? -1 : 1;
        double Turn(int a, int b, int c)
        {
            var x = part.Vertices[face[a]];
            var y = part.Vertices[face[b]];
            var z = part.Vertices[face[c]];
            return winding * (((double)y[u] - x[u]) * ((double)z[v] - x[v]) -
                              ((double)y[v] - x[v]) * ((double)z[u] - x[u]));
        }
        bool convex = true;
        for (int i = 0; i < n; i++)
            if (Turn((i + n - 1) % n, i, (i + 1) % n) < 0) { convex = false; break; }
        if (convex)
        {
            for (int i = 1; i < n - 1; i++) Emit(0, i, i + 1);
            return;
        }
        var ring = Enumerable.Range(0, n).ToList();
        int checks = 0;
        while (ring.Count > 3)
        {
            bool found = false;
            for (int i = 0; i < ring.Count; i++)
            {
                int a = ring[(i + ring.Count - 1) % ring.Count], b = ring[i], c = ring[(i + 1) % ring.Count];
                if (Turn(a, b, c) <= 0) continue;
                bool blocked = false;
                foreach (int p in ring)
                {
                    if (++checks > 20_000_000) throw new InvalidDataException("A face is too complex. Triangulate it before importing.");
                    if (p != a && p != b && p != c && Turn(a,b,p) >= 0 && Turn(b,c,p) >= 0 && Turn(c,a,p) >= 0)
                    {
                        blocked = true;
                        break;
                    }
                }
                if (blocked) continue;
                Emit(a, b, c);
                ring.RemoveAt(i);
                found = true;
                break;
            }
            if (!found) throw new InvalidDataException("A face could not be triangulated. Check for self-intersections.");
        }
        Emit(ring[0], ring[1], ring[2]);
    }
}

