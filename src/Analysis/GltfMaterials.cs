using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;

namespace RevSculta;

internal sealed partial class GltfAsset
{
    const string UvExtension = "KHR_texture_transform";
    static readonly string[] MaterialSlots = ["baseColor", "metallicRoughness", "normal", "occlusion", "emissive"];
    static readonly string[] AlternateImages = ["KHR_texture_basisu", "EXT_texture_webp", "EXT_texture_avif", "MSFT_texture_dds"];

    static string MaterialNumber(JsonNode? n, float fallback = 1) =>
        (n?.GetValue<float>() ?? fallback).ToString("G7", CultureInfo.InvariantCulture);

    static string MaterialVector(JsonNode? n, string fallback) =>
        n is JsonArray { Count: >= 2 and <= 4 } a ? "[" + string.Join(",", a.Select(v => MaterialNumber(v))) + "]" : fallback;

    static JsonObject MaterialObject(JsonObject parent, string key) =>
        (parent[key] ??= new JsonObject()).AsObject();

    static bool PbrSlot(string slot) => slot is "baseColor" or "metallicRoughness";

    static int MaterialUvSet(JsonNode info) =>
        (info["extensions"]?[UvExtension]?["texCoord"] ?? info["texCoord"])?.GetValue<int>() ?? 0;

    IEnumerable<(int mesh, int primitive, JsonObject attributes)> MaterialUsers(int id)
    {
        var meshes = Items("meshes");
        for (int i = 0; i < meshes.Count; i++)
        {
            if (meshes[i]?["primitives"] is not JsonArray primitives) continue;
            for (int j = 0; j < primitives.Count; j++)
                if (primitives[j]?["material"]?.GetValue<int>() == id && primitives[j]?["attributes"] is JsonObject a)
                    yield return (i, j, a);
        }
    }

    string InspectMaterials(string section, int index, int start, int limit)
    {
        int count = Items(section).Count;
        var text = new StringBuilder($"{section} count={count} (zero-based)");
        if (index >= count) throw new ArgumentOutOfRangeException(nameof(index));
        if (index >= 0) { start = index; limit = 1; }
        for (int i = start; i < count && i - start < limit; i++)
        {
            var item = Get(section, i);
            text.AppendLine().Append($"{i} {Label(item)}");
            if (section == "images")
            {
                string storage = item["uri"]?.GetValue<string>() is string uri
                    ? (uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ? "data URI" : "external")
                    : $"bufferView={Id(item, "bufferView")}";
                text.Append($" {storage}");
                if (item["mimeType"]?.GetValue<string>() is { } mime) text.Append($" {mime[..Math.Min(40, mime.Length)]}");
                if (index >= 0) text.Append($" bytes={ImageBytes(i).Length}");
            }
            else if (section == "textures")
            {
                if (item["source"] is not null) text.Append($" image={Id(item, "source")}");
                if (item["sampler"] is not null) text.Append($" sampler={Id(item, "sampler")}");
                foreach (string ext in AlternateImages)
                    if (item["extensions"]?[ext] is JsonObject alt) text.Append($" {ext} image={Id(alt, "source")}");
            }
            else
            {
                var pbr = item["pbrMetallicRoughness"];
                text.Append($" baseColor={MaterialVector(pbr?["baseColorFactor"], "[1,1,1,1]")}");
                text.Append($" metallic={MaterialNumber(pbr?["metallicFactor"])} roughness={MaterialNumber(pbr?["roughnessFactor"])}");
                if (item["emissiveFactor"] != null) text.Append($" emissive={MaterialVector(item["emissiveFactor"], "[0,0,0]")}");
                foreach (string slot in MaterialSlots)
                {
                    if ((PbrSlot(slot) ? pbr : item)?[slot + "Texture"] is not JsonObject info) continue;
                    text.Append($" {slot}Texture={Id(info, "index")} UV{MaterialUvSet(info)}");
                    if (info["extensions"]?[UvExtension] is JsonObject tr)
                    {
                        text.Append($" scale={MaterialVector(tr["scale"], "[1,1]")} offset={MaterialVector(tr["offset"], "[0,0]")}");
                        text.Append($" rotation={MaterialNumber(tr["rotation"], 0)}");
                    }
                }
                if (index >= 0)
                {
                    text.Append(" mesh:primitive=");
                    var uses = MaterialUsers(i).Take(17).ToArray();
                    text.Append(string.Join(",", uses.Take(16).Select(u => $"{u.mesh}:{u.primitive}")));
                    if (uses.Length == 17) text.Append(",…");
                }
            }
        }
        return text.ToString();
    }

    static float MaterialScalar(JsonNode? v, bool unitRange)
    {
        if (v is not JsonValue value || !value.TryGetValue<float>(out var f) || !float.IsFinite(f) ||
            (unitRange && (f < 0 || f > 1)))
            throw new ArgumentException(unitRange ? "Material factors must be numbers from 0 to 1." : "Use finite UV values.");
        return f;
    }

    static JsonArray MaterialArray(JsonNode? value, int length, bool unitRange)
    {
        if (value is not JsonArray a || a.Count != length) throw new ArgumentException($"Expected {length} numbers.");
        foreach (var component in a) MaterialScalar(component, unitRange);
        return a.DeepClone().AsArray();
    }

    void SetMaterialImage(JsonObject image, string path)
    {
        byte[] bytes = ReadReplacement(path);
        ReadOnlySpan<byte> data = bytes;
        string type = MimeOf(data);
        bool complete = type switch
        {
            "image/png" => data.Length >= 45 && data.Slice(12,4).SequenceEqual("IHDR"u8)
                && data.Slice(data.Length-8,4).SequenceEqual("IEND"u8),
            "image/jpeg" => data.Length >= 12 && data.EndsWith(new byte[]{255,217}),
            _ => false
        };
        if (!complete) throw new InvalidDataException("Replacement must be a complete PNG or JPEG image.");
        image.Remove("uri");
        image["bufferView"] = AddView(bytes);
        image["mimeType"] = type;
    }

    int NewMaterialTexture(string path)
    {
        var image = new JsonObject();
        SetMaterialImage(image, path);
        int source = AppendItem("images", image);
        return AppendItem("textures", new JsonObject { ["source"] = source });
    }

    void EditMaterial(JsonObject op)
    {
        string? kind = op["op"]?.GetValue<string>();
        if (kind == "image")
        {
            int id = Id(op, "image");
            var image = Get("images", id);
            foreach (var texture in Items("textures"))
                foreach (string ext in AlternateImages)
                    if (texture?["extensions"]?[ext]?["source"]?.GetValue<int>() == id)
                        throw new InvalidDataException($"Image {id} is a {ext} source. Set a new material texture by path instead.");
            SetMaterialImage(image, op["path"]?.GetValue<string>() ?? throw new ArgumentException("Supply an image path."));
            return;
        }
        if (kind is not ("material" or "uv")) throw new ArgumentException("Unknown material operation.");
        int material = Id(op, "material");
        var mat = Get("materials", material);
        string slot = op["slot"]?.GetValue<string>() ?? "baseColor";
        if (!MaterialSlots.Contains(slot)) throw new ArgumentException("Unknown texture slot. Use " + string.Join(", ", MaterialSlots));
        string key = slot + "Texture";
        if (kind == "uv")
        {
            if ((PbrSlot(slot) ? mat["pbrMetallicRoughness"] : mat)?[key] is not JsonObject info)
                throw new ArgumentException($"Bind a {slot} texture before changing its UV transform.");
            if (!new[]{"scale","offset","rotation","texCoord"}.Any(op.ContainsKey))
                throw new ArgumentException("Specify UV scale, offset, rotation in radians or texCoord.");
            var tr = MaterialObject(MaterialObject(info, "extensions"), UvExtension);
            foreach (string field in new[]{"scale","offset"})
                if (op.ContainsKey(field)) tr[field] = MaterialArray(op[field], 2, false);
            if (op.ContainsKey("rotation")) tr["rotation"] = MaterialScalar(op["rotation"], false);
            if (op.ContainsKey("texCoord")) tr["texCoord"] = Id(op, "texCoord");
            var used = (doc["extensionsUsed"] ??= new JsonArray()).AsArray();
            if (!used.Any(k => k?.GetValue<string>() == UvExtension)) used.Add(UvExtension);
            EnsureMaterialUvs(material, MaterialUvSet(info));
            return;
        }

        if (!new[]{"name","baseColor","metallic","roughness","emissive","texture","path"}.Any(op.ContainsKey))
            throw new ArgumentException("Specify a material factor, name, texture index or image path.");
        if (op.ContainsKey("name"))
            mat["name"] = op["name"]?.GetValue<string>() ?? throw new ArgumentException("Expected a material name.");
        if (op.ContainsKey("emissive")) mat["emissiveFactor"] = MaterialArray(op["emissive"], 3, true);
        if (op.ContainsKey("baseColor"))
            MaterialObject(mat, "pbrMetallicRoughness")["baseColorFactor"] = MaterialArray(op["baseColor"], 4, true);
        foreach (string field in new[]{"metallic","roughness"})
            if (op.ContainsKey(field)) MaterialObject(mat, "pbrMetallicRoughness")[field + "Factor"] = MaterialScalar(op[field], true);
        if (!op.ContainsKey("texture") && !op.ContainsKey("path")) return;
        if (op.ContainsKey("texture") && op.ContainsKey("path")) throw new ArgumentException("Use either texture or path.");
        var owner = PbrSlot(slot) ? MaterialObject(mat, "pbrMetallicRoughness") : mat;
        if (op.ContainsKey("texture") && op["texture"] is null) { owner.Remove(key); return; }
        int textureId = op.ContainsKey("texture") ? Id(op, "texture") :
            NewMaterialTexture(op["path"]?.GetValue<string>() ?? throw new ArgumentException("Supply an image path."));
        Get("textures", textureId);
        var binding = MaterialObject(owner, key);
        binding["index"] = textureId;
        EnsureMaterialUvs(material, MaterialUvSet(binding));
    }

    // Sculta's static GLB export has positions but no UVs. Keep every authored
    // UV set intact. For a missing first set, project onto the two longest axes.
    void EnsureMaterialUvs(int material, int set)
    {
        var generated = new Dictionary<int,int>();
        foreach (var use in MaterialUsers(material))
        {
            string key = $"TEXCOORD_{set}";
            if (use.attributes[key] != null) continue;
            if (set != 0) throw new InvalidDataException($"Mesh {use.mesh} primitive {use.primitive} has no {key}.");
            int position = Id(use.attributes, "POSITION");
            if (!generated.TryGetValue(position, out int accessor))
                generated[position] = accessor = ProjectMaterialUvs(position);
            use.attributes[key] = accessor;
        }
    }

    int ProjectMaterialUvs(int position)
    {
        var a = Get("accessors", position);
        int count = Id(a, "count");
        if (a["type"]?.GetValue<string>() != "VEC3" || Id(a, "componentType") != 5126 ||
            a["sparse"] != null || a["bufferView"] == null || count is < 1 or > 33_000_000)
            throw new InvalidDataException("Automatic UV projection needs dense FLOAT VEC3 positions. Supply authored TEXCOORD_0.");
        var view = Get("bufferViews", Id(a, "bufferView"));
        if (view["extensions"]?["EXT_meshopt_compression"] != null || view["extensions"]?["KHR_meshopt_compression"] != null)
            throw new InvalidDataException("A compressed mesh needs authored UVs.");
        var buffer = Buffer(Id(view, "buffer"));
        int offset = view["byteOffset"]?.GetValue<int>() ?? 0, length = Id(view, "byteLength");
        int first = a["byteOffset"]?.GetValue<int>() ?? 0, stride = view["byteStride"]?.GetValue<int>() ?? 12;
        if (offset < 0 || first < 0 || stride is < 12 or > 252 || stride % 4 != 0 ||
            (long)offset + length > buffer.Length || first + (long)(count - 1) * stride + 12 > length)
            throw new InvalidDataException("Position data outside its buffer view.");
        Vector3 Read(int i)
        {
            var src = buffer.Span[(offset + first + i * stride)..];
            return new(BinaryPrimitives.ReadSingleLittleEndian(src), BinaryPrimitives.ReadSingleLittleEndian(src[4..]),
                       BinaryPrimitives.ReadSingleLittleEndian(src[8..]));
        }
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        for (int i = 0; i < count; i++)
        {
            var v = Read(i);
            if (!float.IsFinite(v.X) || !float.IsFinite(v.Y) || !float.IsFinite(v.Z))
                throw new InvalidDataException("Non-finite position.");
            min = Vector3.Min(min, v);
            max = Vector3.Max(max, v);
        }
        double Size(int axis) => (double)max[axis] - min[axis];
        var axes = Enumerable.Range(0, 3).OrderByDescending(Size).ToArray();
        float Uv(Vector3 v, int axis) => Size(axis) == 0 ? 0.5f : (float)(((double)v[axis] - min[axis]) / Size(axis));
        var bytes = new byte[count * 8];
        for (int i = 0; i < count; i++)
        {
            var v = Read(i);
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * 8), Uv(v, axes[0]));
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * 8 + 4), 1 - Uv(v, axes[1]));
        }
        int uvView = AddView(bytes);
        Get("bufferViews", uvView)["target"] = 34962;
        return AddAccessor(new JsonObject { ["bufferView"] = uvView, ["componentType"] = 5126, ["count"] = count, ["type"] = "VEC2" });
    }
}
