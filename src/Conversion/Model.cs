using System.Numerics;

namespace RevSculta;

internal sealed class Model
{
    public List<Part> Parts { get; } = [];
    public List<string> Warnings { get; } = [];
    public List<string> Comments { get; } = [];
    public bool IsGltf { get; private set; }
    public string Source { get; private set; } = "";

    public static Model Open(string path)
    {
        path = Path.GetFullPath(path);
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (new FileInfo(path).Length > 512L * 1024 * 1024)
            throw new InvalidDataException("This file exceeds 512 MB. Split it into smaller files.");
        var model = ext switch
        {
            ".glb" or ".gltf" => GltfReader.Read(path),
            ".mesh" => MeshReader.Read(path),
            ".xml" when path.EndsWith(".mesh.xml", StringComparison.OrdinalIgnoreCase) => MeshReader.Read(path),
            ".obj" or ".stl" or ".off" or ".ply" => SurfaceReader.Read(path),
            _ => throw new InvalidDataException("Choose a GLB, glTF, MESH, MESH.XML, OBJ, STL, PLY, or OFF file.")
        };
        model.IsGltf = ext is ".glb" or ".gltf";
        model.Source = path;
        if (model.Parts.Count > 4096 || model.Parts.Sum(p => (long)p.Indices.Count) > 33000000)
            throw new InvalidDataException("Split the model into files with at most 4,096 parts and 11 million triangles each.");
        int removed = 0;
        foreach (var p in model.Parts) removed += p.Prepare();
        if (removed > 0) model.Warnings.Add(removed==1 ? "Removed one zero-area triangle." : $"Removed {removed:N0} zero-area triangles.");
        model.Parts.RemoveAll(p => p.Indices.Count == 0);
        if (model.Parts.Count == 0) throw new InvalidDataException("This file contains no usable triangles.");
        return model;
    }

    public (Vector3 Min, Vector3 Max) Bounds()
    {
        Vector3 min = new(float.MaxValue), max = new(float.MinValue);
        foreach (var p in Parts.Where(p => p.Include))
        {
            min = Vector3.Min(min, p.Min);
            max = Vector3.Max(max, p.Max);
        }
        return (min, max);
    }

    public Model Split()
    {
        var result = new Model { IsGltf = IsGltf, Source = Source };
        result.Warnings.AddRange(Warnings);
        result.Comments.AddRange(Comments);
        foreach (var part in Parts)
        {
            // Only within one source part. Coincident positions have already
            // been welded by Prepare, including those from individual STL faces.
            int[] parents = Enumerable.Repeat(-1,part.Vertices.Count).ToArray();
            int Root(int n)
            {
                while (parents[n] >= 0)
                {
                    if (parents[parents[n]] >= 0) parents[n] = parents[parents[n]];
                    n = parents[n];
                }
                return n;
            }
            int count = parents.Length;
            void Join(int a,int b)
            {
                a = Root(a); b = Root(b);
                if (a == b) return;
                if (parents[a] > parents[b]) (a,b) = (b,a);
                parents[a] += parents[b];
                parents[b] = a;
                --count;
            }
            var ids = part.Indices;
            for (int i=0; i<ids.Count; i+=3)
            {
                Join(ids[i],ids[i+1]);
                Join(ids[i],ids[i+2]);
            }
            if (count + result.Parts.Count > 4096)
                throw new InvalidDataException("Splitting would create more than 4,096 meshes. Keep the original grouping.");
            if (count == 1) { result.Parts.Add(part); continue; }
            Dictionary<int,Part> pieces = [];
            var local = new int[parents.Length];
            foreach (int i in ids)
            {
                int root = Root(i);
                if (!pieces.TryGetValue(root, out var item))
                {
                    item = new Part($"{part.Name} · {pieces.Count+1}")
                    {
                        Color = part.Color, Include = part.Include,
                        Group = (part.Group + "/" + part.Name).Trim('/')
                    };
                    pieces.Add(root,item);
                }
                if (local[i] == 0)
                {
                    item.Vertices.Add(part.Vertices[i]);
                    local[i] = item.Vertices.Count;
                }
                item.Indices.Add(local[i]-1);
            }
            foreach (var item in pieces.Values)
            {
                item.Prepare();
                result.Parts.Add(item);
            }
        }
        return result;
    }
}

internal sealed class Part(string name)
{
    public string Name { get; set; } = name;
    public string Group { get; set; } = "";
    public List<Vector3> Vertices { get; } = [];
    public List<int> Indices { get; } = [];
    public Vector4? Color { get; set; }
    public bool Include { get; set; } = true;
    public Vector3 Min { get; private set; }
    public Vector3 Max { get; private set; }
    public Vector3 Center => (Min + Max) * .5f;
    public Shape? Shape { get; private set; }
    public bool Closed { get; private set; }
    public double SmallestFace { get; private set; } = double.MaxValue;

    public bool CanEmbed(double factor) => Closed && SmallestFace*factor*factor > 1.1e-10;

    // Merge positions split by UV/normals, without moving or smoothing the surface.
    public int Prepare()
    {
        Name = new string(Name.Where(c => !char.IsControl(c) && c != '\u2028' && c != '\u2029').Take(96).ToArray()).Trim();
        if (Name == "") Name = "Teil";
        if (Color is Vector4 c && float.IsFinite(c.X+c.Y+c.Z+c.W)) Color = Vector4.Clamp(c, Vector4.Zero, Vector4.One);
        else Color = null;
        if (Indices.Count % 3 != 0) throw new InvalidDataException("Incomplete triangle index list.");
        Dictionary<Vector3, int> map = new();
        Vector3 min = new(float.MaxValue), max = new(float.MinValue);
        int cursor = 0;
        Vector3 Vertex(int i)
        {
            if ((uint)i >= Vertices.Count) throw new InvalidDataException("A vertex index is outside the mesh.");
            var v = Vertices[i];
            if (!(v.LengthSquared() <= 1e30f)) throw new InvalidDataException("Coordinates are invalid or too large.");
            return v;
        }
        void Write(Vector3 v)
        {
            if (!map.TryGetValue(v, out int index))
            {
                map.Add(v, index = map.Count);
                min = Vector3.Min(min, v);
                max = Vector3.Max(max, v);
            }
            Indices[cursor++] = index;
        }
        for (int i = 0; i < Indices.Count; i += 3)
        {
            var a = Vertex(Indices[i]);
            var b = Vertex(Indices[i+1]);
            var d = Vertex(Indices[i+2]);
            var cross = Vector3.Cross(b-a,d-a);
            if (cross == Vector3.Zero) continue;
            SmallestFace = Math.Min(SmallestFace,cross.Length());
            Write(a); Write(b); Write(d);
        }
        int removed = (Indices.Count - cursor)/3;
        Indices.RemoveRange(cursor, Indices.Count - cursor);
        Vertices.Clear();
        foreach (var point in map.Keys) Vertices.Add(point);
        Min = min; Max = max;
        Shape = cursor>36 ? RevSculta.Shape.GriddedBox(this) : null;
        Closed = Shape!=null;
        if (!Closed && cursor > 0 && cursor <= 65536*3)
        {
            Closed = RevSculta.Shape.IsClosed(this);
            if (Closed) Shape = RevSculta.Shape.Recognize(this);
        }
        if (Vertices.Capacity > Vertices.Count * 2) Vertices.TrimExcess();
        return removed;
    }
}

