using System.Buffers.Binary;
using System.IO;
using System.Numerics;
using System.Text.Json;

namespace RevSculta;

/// <summary>Reads glTF 2.0 geometry in scene space. No texture or network requests.</summary>
internal static class GltfReader
{
    const int MaxBytes = 512 * 1024 * 1024;
    const int MaxNodes = 100_000;
    const int MaxParts = 4096;

    public static Model Read(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            if (stream.Length > MaxBytes)
                throw new InvalidDataException("The GLB or glTF file exceeds the 512 MiB limit.");
            var data = new byte[stream.Length];
            stream.ReadExactly(data);
            ReadOnlyMemory<byte> json = data, bin = default;
            if (data.AsSpan().StartsWith("glTF"u8))
            {
                if (data.Length < 20 || U32(data, 4) != 2 || U32(data, 8) != data.Length)
                    throw new InvalidDataException("Invalid GLB file length or version. Use GLB 2.0.");
                json = default;
                for (int offset = 12; offset < data.Length;)
                {
                    if (data.Length - offset < 8) throw Invalid();
                    int size = checked((int)U32(data, offset));
                    uint kind = U32(data, offset + 4);
                    if (size > data.Length - offset - 8 || size % 4 != 0) throw Invalid();
                    if (offset == 12 && kind == 0x4E4F534A) json = data.AsMemory(offset + 8, size);
                    if (kind == 0x004E4942 && bin.IsEmpty) bin = data.AsMemory(offset + 8, size);
                    offset += size + 8;
                }
                if (json.IsEmpty) throw Invalid();
            }
            if (json.Span.StartsWith("\uFEFF"u8)) json = json[3..];
            using var document = JsonDocument.Parse(json);
            return new Scene(document.RootElement, Path.GetDirectoryName(Path.GetFullPath(path))!, bin).Read();
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or FormatException
            or InvalidOperationException or ArgumentException or IndexOutOfRangeException or OverflowException)
        {
            throw Invalid(ex);
        }
    }

    static InvalidDataException Invalid(Exception? inner = null) =>
        new("The glTF structure, geometry, or binary data is incomplete or invalid.", inner);
    static uint U32(ReadOnlySpan<byte> data, int offset = 0) => BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
    static int Number(JsonElement obj, string key, int fallback = 0) =>
        obj.TryGetProperty(key, out var value) ? value.GetInt32() : fallback;
    static string Name(JsonElement obj) =>
        obj.TryGetProperty("name", out var value) ? value.GetString()?.Trim() ?? "" : "";
    static bool Has(JsonElement obj, string key) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key, out _);
    static IEnumerable<JsonElement> Items(JsonElement obj, string key) =>
        obj.TryGetProperty(key, out var value) ? value.EnumerateArray() : [];

    static Vector3 XYZ(JsonElement a) => new(a[0].GetSingle(), a[1].GetSingle(), a[2].GetSingle());
    static Matrix4x4 Transform(JsonElement node)
    {
        // glTF uses column vectors, System.Numerics row vectors. Read the stored
        // column-major entries as rows and compose local * parent.
        if (node.TryGetProperty("matrix", out var matrix))
        {
            if (matrix.GetArrayLength() != 16) throw Invalid();
            var m = matrix.EnumerateArray().Select(v => v.GetSingle()).ToArray();
            return new(m[0], m[1], m[2], m[3], m[4], m[5], m[6], m[7],
                       m[8], m[9], m[10], m[11], m[12], m[13], m[14], m[15]);
        }
        var scale = node.TryGetProperty("scale", out var s) ? XYZ(s) : Vector3.One;
        var rotation = node.TryGetProperty("rotation", out var r) ? new Quaternion(XYZ(r), r[3].GetSingle()) : Quaternion.Identity;
        var translation = node.TryGetProperty("translation", out var t) ? XYZ(t) : Vector3.Zero;
        return Transform(scale, rotation, translation);
    }

    static Matrix4x4 Transform(Vector3 scale, Quaternion rotation, Vector3 translation) =>
        Matrix4x4.CreateScale(scale) * Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(rotation))
        * Matrix4x4.CreateTranslation(translation);

    sealed class Scene(JsonElement root, string directory, ReadOnlyMemory<byte> binary)
    {
        readonly Model model = new();
        readonly Dictionary<int, ReadOnlyMemory<byte>> buffers = [];
        readonly HashSet<int> visited = [];
        int remainingBytes = MaxBytes, remainingVertices = 33_000_000, remainingTriangles = 11_000_000;
        int primitiveCount;
        bool yUp = true;

        void Warn(string message)
        {
            if (!model.Warnings.Contains(message)) model.Warnings.Add(message);
        }

        void Comments(JsonElement item)
        {
            if (!item.TryGetProperty("extras", out var extras) || extras.ValueKind != JsonValueKind.Object) return;
            foreach (var field in extras.EnumerateObject())
            {
                if (model.Comments.Count == 1000) break;
                if (field.Name.ToLowerInvariant() is not ("comment" or "comments" or "description" or "note" or "notes")
                    || field.Value.ValueKind != JsonValueKind.String) continue;
                var text = field.Value.GetString()!.Trim();
                if (text.Length == 0) continue;
                string prefix = Name(item) is { Length: > 0 } label ? label + " · " : "";
                model.Comments.Add(new string((prefix + text).Take(256).Select(c => char.IsControl(c) ? ' ' : c).ToArray()));
            }
        }

        public Model Read()
        {
            var asset = root.GetProperty("asset");
            if (asset.GetProperty("version").GetString() != "2.0")
                throw new InvalidDataException("Only glTF 2.0 and GLB 2.0 are supported.");
            Comments(root);
            Comments(asset);
            foreach (var mesh in Items(root, "meshes")) Comments(mesh);
            if (asset.TryGetProperty("extras", out var extras) && Has(extras, "sculta_yup"))
                yUp = extras.GetProperty("sculta_yup").GetBoolean();
            else if (asset.TryGetProperty("generator", out var generator) && generator.GetString() is string gen)
                yUp = !(gen.StartsWith("sculta-core 0.2") || gen.StartsWith("sculta-core 0.4"));

            foreach (var ext in Items(root, "extensionsRequired"))
                if (ext.GetString() is "KHR_draco_mesh_compression" or "EXT_meshopt_compression" or "KHR_meshopt_compression")
                    throw Compressed();
            if (Has(root, "skins") || Has(root, "animations"))
                Warn("This preview uses the base pose. Use Edit GLB or edit_gltf to preserve and edit skins and animations.");
            if (Has(root, "textures"))
                Warn("The preview shows base colors. Use Edit GLB or edit_gltf to keep texture images and UVs.");

            if (root.TryGetProperty("scenes", out var scenes))
            {
                if (scenes.GetArrayLength() > 1)
                    Warn("The file contains multiple scenes. Only the default scene was imported.");
                var active = scenes[Number(root, "scene")];
                Comments(active);
                foreach (var id in Items(active, "nodes"))
                    Visit(id.GetInt32(), Matrix4x4.Identity, "", 0);
            }
            else if (root.TryGetProperty("nodes", out var nodes))
            {
                if (nodes.GetArrayLength() > MaxNodes) throw Invalid();
                var children = new HashSet<int>();
                foreach (var node in nodes.EnumerateArray())
                    foreach (var child in Items(node, "children"))
                        children.Add(child.GetInt32());
                for (int i = 0; i < nodes.GetArrayLength(); i++)
                    if (!children.Contains(i)) Visit(i, Matrix4x4.Identity, "", 0);
            }
            else
            {
                int id = 0;
                foreach (var mesh in Items(root, "meshes"))
                    ReadMesh(mesh, id++, Matrix4x4.Identity, "", "");
            }
            if (model.Parts.Count == 0)
                throw new InvalidDataException("The selected glTF scene contains no triangles.");
            return model;
        }

        static InvalidDataException Compressed() =>
            new("Draco or Meshopt compression detected. Export the model as an uncompressed GLB file.");

        static string JoinGroup(string parent, string child)
        {
            if (child.Length == 0) return parent;
            var group = parent.Length == 0 ? child : parent + "/" + child;
            if (group.Length > 4096) throw Invalid();
            return group;
        }

        void Visit(int index, Matrix4x4 parent, string group, int depth)
        {
            if (depth > 256 || visited.Count >= MaxNodes || !visited.Add(index))
                throw new InvalidDataException("The glTF hierarchy is too large or references the same node more than once.");
            var node = root.GetProperty("nodes")[index];
            Comments(node);
            var world = Transform(node) * parent;
            var name = Name(node);
            if (node.TryGetProperty("mesh", out var meshId))
            {
                int id = meshId.GetInt32();
                var mesh = root.GetProperty("meshes")[id];
                if (node.TryGetProperty("extensions", out var ext) && Has(ext, "EXT_mesh_gpu_instancing"))
                {
                    if (name.Length == 0) name = Name(mesh) is { Length: > 0 } label ? label : $"Mesh_{id + 1}";
                    int i = 0;
                    foreach (var transform in Instances(ext.GetProperty("EXT_mesh_gpu_instancing").GetProperty("attributes")))
                        ReadMesh(mesh, id, transform * world, JoinGroup(group, name), $"{name}_{++i}");
                }
                else ReadMesh(mesh, id, world, group, name);
            }
            var subGroup = JoinGroup(group, name);
            foreach (var child in Items(node, "children"))
                Visit(child.GetInt32(), world, subGroup, depth + 1);
        }

        IEnumerable<Matrix4x4> Instances(JsonElement attributes)
        {
            var scales = attributes.TryGetProperty("SCALE", out var s)
                ? Accessor(s.GetInt32(), "VEC3", 3, MaxParts, Position) : null;
            var translations = attributes.TryGetProperty("TRANSLATION", out var t)
                ? Accessor(t.GetInt32(), "VEC3", 3, MaxParts, Position) : null;
            var rotations = attributes.TryGetProperty("ROTATION", out var r)
                ? Accessor(r.GetInt32(), "VEC4", 4, MaxParts, Rotation) : null;
            int count = scales?.Length ?? translations?.Length ?? rotations?.Length ?? 0;
            if (count == 0 || (scales?.Length ?? count) != count || (translations?.Length ?? count) != count ||
                (rotations?.Length ?? count) != count)
                throw new InvalidDataException("Incomplete transform data for glTF instances.");
            for (int i = 0; i < count; i++)
                yield return Transform(scales?[i] ?? Vector3.One, rotations?[i] ?? Quaternion.Identity,
                    translations?[i] ?? Vector3.Zero);
        }

        void ReadMesh(JsonElement mesh, int id, Matrix4x4 world, string group, string nodeName)
        {
            var meshName = Name(mesh);
            var name = nodeName.Length > 0 ? nodeName : meshName.Length > 0 ? meshName : $"Mesh_{id + 1}";
            var primitives = mesh.GetProperty("primitives");
            bool multiple = primitives.GetArrayLength() > 1;
            if (multiple) group = JoinGroup(group, name);
            int number = 0;
            foreach (var p in primitives.EnumerateArray())
            {
                if (++primitiveCount > MaxParts)
                    throw new InvalidDataException($"The glTF scene contains more than {MaxParts} submeshes.");
                number++;
                int mode = Number(p, "mode", 4);
                if (mode is not (4 or 5 or 6))
                {
                    Warn("Points and lines without triangular faces were skipped.");
                    continue;
                }
                if (p.TryGetProperty("extensions", out var ext) && Has(ext, "KHR_draco_mesh_compression"))
                    throw Compressed();
                var attributes = p.GetProperty("attributes");
                if (Has(attributes, "COLOR_0")) Warn("Vertex colors were skipped.");
                if (Has(p, "targets")) Warn("For meshes with morph targets, only the undeformed base geometry was imported.");
                var part = new Part(name) { Group = group };
                string suffix = "";
                if (p.TryGetProperty("material", out var materialIndex))
                {
                    var mat = root.GetProperty("materials")[materialIndex.GetInt32()];
                    suffix = Name(mat);
                    if (mat.TryGetProperty("pbrMetallicRoughness", out var pbr) && pbr.TryGetProperty("baseColorFactor", out var c))
                        part.Color = new(Srgb(c[0].GetSingle()), Srgb(c[1].GetSingle()), Srgb(c[2].GetSingle()), c[3].GetSingle());
                }
                if (multiple) part.Name += "_" + (suffix.Length == 0 ? number.ToString() : suffix);

                var positions = Accessor(attributes.GetProperty("POSITION").GetInt32(), "VEC3", 3, remainingVertices, Position);
                remainingVertices -= positions.Length;
                part.Vertices.EnsureCapacity(positions.Length);
                foreach (var position in positions)
                {
                    var v = Vector3.Transform(position, world);
                    if (!float.IsFinite(v.X) || !float.IsFinite(v.Y) || !float.IsFinite(v.Z)) throw Invalid();
                    part.Vertices.Add(yUp ? new Vector3(v.X, -v.Z, v.Y) : v);
                }
                int[]? indices = p.TryGetProperty("indices", out var ia) ?
                    Accessor(ia.GetInt32(), "SCALAR", 1, remainingTriangles * 3, Index) : null;
                int count = indices?.Length ?? positions.Length;
                if (count < 3 || mode == 4 && count % 3 != 0) throw Invalid();
                int triangleCount = mode == 4 ? count / 3 : count - 2;
                if ((remainingTriangles -= triangleCount) < 0) throw TooLarge();
                part.Indices.EnsureCapacity(triangleCount * 3);
                bool mirrored = world.GetDeterminant() < 0;
                for (int i = 2; i < count; i += mode == 4 ? 3 : 1)
                {
                    int first = mode == 6 ? 0 : i - 2;
                    int a = indices?[first] ?? first, b = indices?[i - 1] ?? i - 1, c = indices?[i] ?? i;
                    if (a >= positions.Length || b >= positions.Length || c >= positions.Length) throw Invalid();
                    if (a == b || a == c || b == c) continue;
                    // Strip triangles alternate winding. Mirroring reverses it once more.
                    if (mirrored ^ (mode == 5 && i % 2 == 1)) (b, c) = (c, b);
                    part.Indices.Add(a);
                    part.Indices.Add(b);
                    part.Indices.Add(c);
                }
                if (part.Indices.Count > 0) model.Parts.Add(part);
            }
        }

        static float Srgb(float c) => c <= 0.0031308f ? 12.92f * c : 1.055f * MathF.Pow(c, 1 / 2.4f) - .055f;

        static InvalidDataException TooLarge() =>
            new("The glTF file is too large. Split the scene or reduce the triangle count.");

        static int Width(int type) => type switch
        {
            5120 or 5121 => 1,
            5122 or 5123 => 2,
            5125 or 5126 => 4,
            _ => throw Invalid()
        };

        static int Index(ReadOnlySpan<byte> b, int type, bool normalized) => normalized ? throw Invalid() : type switch
        {
            5121 => b[0],
            5123 => BinaryPrimitives.ReadUInt16LittleEndian(b),
            5125 => checked((int)U32(b)),
            _ => throw Invalid()
        };

        static float Component(ReadOnlySpan<byte> b, int type, bool norm) => type switch
        {
            5126 => BinaryPrimitives.ReadSingleLittleEndian(b),
            5120 => MathF.Max(norm ? -1 : -128, (sbyte)b[0] / (norm ? 127f : 1f)),
            5121 => b[0] / (norm ? 255f : 1f),
            5122 => MathF.Max(norm ? -1 : -32768, BinaryPrimitives.ReadInt16LittleEndian(b) / (norm ? 32767f : 1f)),
            5123 => BinaryPrimitives.ReadUInt16LittleEndian(b) / (norm ? 65535f : 1f),
            _ => throw Invalid()
        };

        static Vector3 Position(ReadOnlySpan<byte> b, int type, bool norm)
        {
            int width = Width(type);
            return new(Component(b, type, norm), Component(b[width..], type, norm), Component(b[(2 * width)..], type, norm));
        }

        static Quaternion Rotation(ReadOnlySpan<byte> b, int type, bool norm) =>
            new(Position(b, type, norm), Component(b[(3 * Width(type))..], type, norm));

        delegate T Decoder<T>(ReadOnlySpan<byte> data, int type, bool normalized);

        // glTF sparse accessors overlay selected elements on an interleaved or zero-filled base.
        T[] Accessor<T>(int id, string shape, int channels, int limit, Decoder<T> decode)
        {
            var a = root.GetProperty("accessors")[id];
            int type = Number(a, "componentType"), count = Number(a, "count");
            if (count < 1 || a.GetProperty("type").GetString() != shape) throw Invalid();
            if (count > limit) throw TooLarge();
            int width = Width(type) * channels;
            bool normalized = a.TryGetProperty("normalized", out var n) && n.GetBoolean();
            var values = new T[count];
            if (Has(a, "bufferView"))
            {
                var span = View(a, count, width, out int stride);
                for (int i = 0; i < count; i++)
                    values[i] = decode(span.Slice(i * stride, width), type, normalized);
            }
            if (a.TryGetProperty("sparse", out var sparse))
            {
                int nSparse = Number(sparse, "count");
                if (nSparse < 1 || nSparse > count) throw Invalid();
                var indexDef = sparse.GetProperty("indices");
                int indexType = Number(indexDef, "componentType");
                var indices = View(indexDef, nSparse, Width(indexType), out int indexStride);
                var patches = View(sparse.GetProperty("values"), nSparse, width, out int valueStride);
                int last = -1;
                for (int i = 0; i < nSparse; i++)
                {
                    int slot = Index(indices[(indexStride * i)..], indexType, false);
                    if (slot <= last || slot >= count) throw Invalid();
                    values[slot] = decode(patches.Slice(valueStride * i, width), type, normalized);
                    last = slot;
                }
            }
            return values;
        }

        ReadOnlySpan<byte> View(JsonElement accessor, int count, int width, out int stride)
        {
            var view = root.GetProperty("bufferViews")[Number(accessor, "bufferView", -1)];
            if (view.TryGetProperty("extensions", out var ext) &&
                (Has(ext, "EXT_meshopt_compression") || Has(ext, "KHR_meshopt_compression")))
                throw Compressed();
            int start = Number(view, "byteOffset"), length = Number(view, "byteLength");
            int offset = Number(accessor, "byteOffset");
            stride = Number(view, "byteStride", width);
            var buffer = Buffer(Number(view, "buffer", -1)).Span;
            if (start < 0 || offset < 0 || length < 0 || start > buffer.Length - length || stride < width ||
                stride > 252 || offset + (count - 1L) * stride + width > length)
                throw new InvalidDataException("The glTF data range extends beyond its binary buffer.");
            return buffer.Slice(start, length)[offset..];
        }

        ReadOnlyMemory<byte> Buffer(int index)
        {
            if (buffers.TryGetValue(index, out var cached)) return cached;
            var b = root.GetProperty("buffers")[index];
            int length = Number(b, "byteLength");
            if (length <= 0) throw Invalid();
            if ((remainingBytes -= length) < 0) throw TooLarge();
            ReadOnlyMemory<byte> bytes;
            if (!b.TryGetProperty("uri", out var value))
            {
                if (index != 0 || binary.Length < length) throw Invalid();
                bytes = binary[..length];
            }
            else
            {
                var uri = value.GetString() ?? throw Invalid();
                var data = new byte[length];
                if (uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                {
                    int comma = uri.IndexOf(',');
                    if (comma < 0 || !uri.AsSpan(0, comma).EndsWith(";base64", StringComparison.OrdinalIgnoreCase)
                        || !Convert.TryFromBase64Chars(uri.AsSpan(comma + 1), data, out int written) || written != length)
                        throw new InvalidDataException("Invalid glTF binary data. Embedded data must use Base64 encoding.");
                }
                else
                {
                    var file = LocalBuffer(uri);
                    using var stream = File.OpenRead(file);
                    if (stream.Length < length) throw new InvalidDataException($"The glTF binary file '{Path.GetFileName(file)}' is too short.");
                    stream.ReadExactly(data);
                }
                bytes = data;
            }
            return buffers[index] = bytes;
        }

        string LocalBuffer(string uri)
        {
            var relative = Uri.UnescapeDataString(uri).Replace('\\', '/');
            var blocked = new InvalidDataException("External glTF buffers must be in the model folder or a subfolder. Links and URLs are blocked.");
            if (relative.Contains(':') || Path.IsPathRooted(relative)) throw blocked;
            string path = directory;
            foreach (string part in relative.Split('/'))
            {
                if (part is "." or "") continue;
                if (part.EndsWith(' ') || part.EndsWith('.') || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                    throw blocked;
                path = Path.Combine(path, part);
                if (!Path.Exists(path))
                    throw new InvalidDataException($"The glTF binary file '{relative}' is missing. Copy all associated files with the model.");
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw blocked;
            }
            if (!File.Exists(path)) throw blocked;
            return path;
        }
    }
}

