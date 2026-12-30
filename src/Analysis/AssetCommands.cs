using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace RevSculta;

// The desktop forms produce the same editable batch as the CLI and MCP tools.
internal static class AssetCommands
{
    public const int PageSize = 6;
    public const string Intro = "Edit the original scene in a new GLB. Sculta conversion settings do not apply here.";
    public const string Status = "IDs start at 0. Add an edit, review the JSON, then save a new GLB.";
    public const string Empty = "[]";
    public record Section(string Name, string Key, string? Index = null, string? Channel = null);
    public record Field(string Name, string Key, string Value);
    public record Command(string Name, string Op, string Hint, params Field[] Fields);

    public static readonly Section[] Sections =
    [
        new("Overview", "summary"), new("Scene nodes", "nodes", "Node ID"),
        new("Animation clips", "animations", "Clip ID"), new("Keyframes", "keys", "Clip ID", "Channel"),
        new("Skins and joints", "skins", "Skin ID"), new("Vertex weights", "weights", "Node ID", "Primitive"),
        new("Materials", "materials", "Material ID"), new("Texture images", "images", "Image ID"),
        new("Texture references", "textures", "Texture ID")
    ];

    public static readonly Command[] Commands =
    [
        new("Scale a node", "node", "Set local X, Y and Z scale. The node's children follow it.",
            new("Node ID","node","0"), new("Scale","scale","1.2, 1.2, 1.2")),
        new("Retime a clip", "animation", "A speed of 2 plays twice as fast. Shift moves the retimed clip in seconds.",
            new("Clip ID","animation","0"), new("Speed","speed","1.25"), new("Shift (s)","shift","0")),
        new("Change a keyframe", "keyframe", "Match the channel. Enter XYZ for translation or scale, XYZW for rotation, or a list of morph weights.",
            new("Clip ID","animation","0"), new("Channel","channel","0"), new("Key ID","key","0"), new("Value","value","0, 0.1, 0")),
        new("Rotate a joint", "joint", "Set the local joint rotation as an XYZW quaternion. Animation may override this pose.",
            new("Skin ID","skin","0"), new("Joint ID","joint","0"), new("Rotation","rotation","0, 0, 0.6, 0.8")),
        new("Move a joint", "joint", "Set a joint's local position in metres. The inverse bind matrix stays unchanged.",
            new("Skin ID","skin","0"), new("Joint ID","joint","0"), new("Translation","translation","0, 0.1, 0")),
        new("Set vertex weights", "weights", "Supply one to four joint IDs and matching weights in the same order.",
            new("Node ID","node","0"), new("Primitive","primitive","0"), new("Vertex ID","vertex","0"),
            new("Joint IDs","joints","0, 1"), new("Weights","weights","0.75, 0.25")),
        new("Replace a shared image", "image", "All textures using this image will change. Select a PNG or JPEG file.",
            new("Image ID","image","0"), new("Image file","path","")),
        new("Assign a new texture", "material", "Choose a PNG or JPEG for this material's base color. Other materials keep their images.",
            new("Material ID","material","0"), new("Image file","path","")),
        new("Set surface properties", "material", "Set linear red, green, blue and alpha values, roughness and metallic strength in the range 0 to 1.",
            new("Material ID","material","0"), new("Base RGBA","baseColor","1, 0.8, 0.3, 1"),
            new("Roughness","roughness","0.7"), new("Metallic","metallic","0")),
        new("Transform texture UVs", "uv", "Adjust base color texture placement. Enter two values for scale and offset. Rotation is in radians.",
            new("Material ID","material","0"), new("Scale UV","scale","1, 2"), new("Offset UV","offset","0, 0"),
            new("Rotation","rotation","0"))
    ];

    public static int Number(string? text,string name, int? fallback = null)
    {
        if (string.IsNullOrWhiteSpace(text) && fallback.HasValue) return fallback.Value;
        if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) || n < 0)
            throw new ArgumentException($"Enter a nonnegative integer for {name}.");
        return n;
    }

    static double Scalar(string text,string name)
    {
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double n) || !double.IsFinite(n))
            throw new ArgumentException($"Enter a number for {name}. Use a decimal point.");
        return n;
    }

    public static string Append(string? batch, Command command, string?[] values)
    {
        var commands = JsonNode.Parse(string.IsNullOrWhiteSpace(batch) ? Empty : batch) as JsonArray ??
            throw new ArgumentException("The edit list must be a JSON array.");
        var op = new JsonObject { ["op"] = command.Op };
        for (int i=0; i<command.Fields.Length; i++)
        {
            var f = command.Fields[i];
            string value = values[i]?.Trim() ?? "";
            if (value.Length == 0) throw new ArgumentException($"Enter a value for {f.Name}.");
            op[f.Key] = f.Key switch
            {
                "path" => JsonValue.Create(value),
                "rotation" when command.Op=="uv" => JsonValue.Create(Scalar(value,f.Name)),
                "rotation" or "translation" or "value" or "weights" or "scale" or "baseColor" or "offset" =>
                    JsonSerializer.SerializeToNode(value.Split(',').Select(v=>Scalar(v,f.Name)).ToArray()),
                "joints" => JsonSerializer.SerializeToNode(value.Split(',').Select(v=>Number(v,f.Name)).ToArray()),
                "speed" or "shift" or "roughness" or "metallic" => JsonValue.Create(Scalar(value,f.Name)),
                _ => JsonValue.Create(Number(value,f.Name))
            };
        }
        commands.Add(op);
        return "[\n  " + string.Join(",\n  ", commands.Select(o=>o?.ToJsonString() ?? "null")) + "\n]";
    }

    public static Task<string> Read(string path, Section section, string? index, string? channel, int start)
    {
        int id = section.Index==null ? -1 : Number(index,section.Index,section.Channel==null ? -1 : 0);
        int secondary = section.Channel==null ? -1 : Number(channel,section.Channel,0);
        return Task.Run(()=>GltfAsset.Inspect(path,section.Key,id,start,PageSize,secondary));
    }

    public static bool CanPage(Section section,string? index,string body,int start)
    {
        if (section.Key=="summary" || (!string.IsNullOrWhiteSpace(index) &&
            section.Key is "images" or "textures" or "materials" or "nodes")) return false;
        // The text inspector reports either "count=N" or "N total" in the header.
        // Only use the header, never names or other user data from the detail rows.
        string header=body.Split('\n',2)[0];
        var m=System.Text.RegularExpressions.Regex.Match(header,@"(?:count=|· )(\d+)");
        return m.Success && int.TryParse(m.Groups[1].Value,out int count)
            ? start+PageSize<count : body.Count(c=>c=='\n')>=PageSize;
    }

    public static Task<string> Save(string path, string? batch, string target)
    {
        if (string.IsNullOrWhiteSpace(batch) || JsonNode.Parse(batch) is not JsonArray { Count: > 0 })
            throw new ArgumentException("Add at least one edit to the list before saving.");
        if (File.Exists(target)) throw new IOException("This file already exists. Choose a new name.");
        return Task.Run(()=>GltfAsset.Edit(path,batch,target));
    }
}
