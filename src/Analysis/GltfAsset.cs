using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace RevSculta;

/// <summary>Edits glTF records without passing the scene through the triangle importer.
/// Source indices stay stable. New binary views live in separate buffers until export.</summary>
internal sealed partial class GltfAsset
{
    const int AssetLimit = 512 * 1024 * 1024;
    const int ImageLimit = 64 * 1024 * 1024;
    const uint Magic = 0x46546C67, JsonChunk = 0x4E4F534A, BinChunk = 0x004E4942;
    readonly JsonObject doc;
    readonly string folder;
    readonly Func<string,string>? resolve;
    readonly Dictionary<int,ReadOnlyMemory<byte>> buffers = [];
    readonly List<(uint Type, ReadOnlyMemory<byte> Bytes)> unknown = [];
    readonly ReadOnlyMemory<byte> primary;
    long byteCount;

    static InvalidDataException BadAsset(string reason) => new("glTF: " + reason);
    static int Id(JsonObject obj, string key) =>
        obj[key] is JsonValue value && value.TryGetValue<int>(out int n) && n>=0
            ? n : throw BadAsset($"Expected a non-negative integer for '{key}'.");
    static string Label(JsonNode? n)
    {
        var name = n?["name"]?.GetValue<string>() ?? "";
        return new string(name.Take(100).Select(c=>char.IsControl(c) ? ' ' : c).ToArray());
    }
    JsonArray Items(string key) => doc[key]?.AsArray() ?? new JsonArray();
    JsonObject Get(string key,int id)
    {
        var all=Items(key);
        return (uint)id<(uint)all.Count && all[id] is JsonObject item ? item :
            throw BadAsset($"Invalid {key} index {id}. Count: {all.Count}.");
    }
    int AppendItem(string key,JsonObject item)
    {
        var list=(doc[key] ??= new JsonArray()).AsArray();
        list.Add(item);
        return list.Count-1;
    }
    int AddAccessor(JsonObject accessor) => AppendItem("accessors",accessor);
    int AddView(byte[] bytes)
    {
        if (bytes.Length==0 || (byteCount+=bytes.Length)>AssetLimit) throw BadAsset("Edited data exceeds the buffer limit or is empty.");
        int buffer=AppendItem("buffers",new JsonObject {["byteLength"]=bytes.Length});
        buffers.Add(buffer,bytes);
        return AppendItem("bufferViews",new JsonObject {["buffer"]=buffer,["byteLength"]=bytes.Length});
    }

    static byte[] LoadBytes(string path,int bound)
    {
        using var file=File.OpenRead(path);
        if (file.Length<1 || file.Length>bound) throw BadAsset($"Expected 1 to {bound} bytes in {Path.GetFileName(path)}.");
        byte[] bytes=new byte[file.Length];
        file.ReadExactly(bytes);
        return bytes;
    }
    GltfAsset(string path,Func<string,string>? resolver=null)
    {
        if (Path.GetExtension(path).ToLowerInvariant() is not (".gltf" or ".glb")) throw BadAsset("Choose a GLB or glTF file.");
        folder=Path.GetDirectoryName(Path.GetFullPath(path))!;
        resolve=resolver;
        var data=LoadBytes(path,AssetLimit);
        ReadOnlyMemory<byte> json=data;
        if(data.AsSpan().StartsWith("glTF"u8))
        {
            uint Word(int at) => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at));
            if (data.Length<20 || Word(4)!=2 || Word(8)!=data.Length) throw BadAsset("Invalid GLB header.");
            for (int i=12;i<data.Length;)
            {
                if (data.Length-i<8) throw BadAsset("Truncated chunk header.");
                int size=checked((int)Word(i));
                uint type=Word(i+4);
                if (size%4!=0 || size>data.Length-i-8) throw BadAsset("Invalid chunk length.");
                var bytes=data.AsMemory(i+8,size);
                if (i==12 && type==JsonChunk) json=bytes;
                else if (i==12 || type==JsonChunk) throw BadAsset("The first and only JSON chunk must come first.");
                else if (type==BinChunk)
                {
                    if (!primary.IsEmpty) throw BadAsset("Multiple BIN chunks.");
                    primary=bytes;
                }
                else unknown.Add((type,bytes));
                i+=size+8;
            }
        }
        if (json.Span.StartsWith("\uFEFF"u8)) json=json[3..];
        doc=JsonNode.Parse(json.Span)?.AsObject() ?? throw BadAsset("Missing JSON document.");
        if(doc["asset"]?["version"]?.GetValue<string>()!="2.0") throw BadAsset("Only glTF 2.0 is supported.");
        if (Items("buffers").Count>65536) throw BadAsset("Too many buffers.");
        foreach (var b in Items("buffers")) byteCount+=Id(b!.AsObject(),"byteLength");
        if(byteCount>AssetLimit) throw BadAsset("Buffers exceed 512 MiB.");
    }

    byte[] Resource(string uri,int limit)
    {
        if (uri.StartsWith("data:",StringComparison.OrdinalIgnoreCase))
        {
            int comma=uri.IndexOf(',');
            if (comma<0 || !uri.AsSpan(0,comma).EndsWith(";base64",StringComparison.OrdinalIgnoreCase)
                || uri.Length-comma-1 > 4L*((limit+2L)/3)) throw BadAsset("Invalid or oversized embedded resource.");
            byte[] data=Convert.FromBase64String(uri[(comma+1)..]);
            if (data.Length>limit) throw BadAsset("Oversized embedded resource.");
            return data;
        }
        var relative=Uri.UnescapeDataString(uri).Replace('\\','/');
        if (relative.Contains(':') || Path.IsPathRooted(relative)) throw BadAsset("Only local, relative resource paths are supported.");
        string file=folder;
        foreach (string part in relative.Split('/'))
        {
            if (part is "" or ".") continue;
            if(part.EndsWith(' ') || part.EndsWith('.') || part.IndexOfAny(Path.GetInvalidFileNameChars())>=0)
                throw BadAsset("Resource paths must stay below the model folder.");
            file=Path.Combine(file,part);
            if ((File.GetAttributes(file)&FileAttributes.ReparsePoint)!=0) throw BadAsset("Linked resources are blocked.");
        }
        return LoadBytes(file,limit);
    }
    ReadOnlyMemory<byte> Buffer(int index)
    {
        if(buffers.TryGetValue(index,out var bytes)) return bytes;
        var b=Get("buffers",index);
        int size=Id(b,"byteLength");
        if (b["uri"] is JsonNode uri) bytes=Resource(uri.GetValue<string>(),Aligned(size));
        else if(index==0) bytes=primary;
        else throw BadAsset("Missing buffer URI.");
        if(size<1 || bytes.Length<size) throw BadAsset("Incomplete binary data.");
        return buffers[index]=bytes[..size];
    }
    byte[] ImageBytes(int index)
    {
        var image=Get("images",index);
        if (image["uri"] is JsonNode uri) return Resource(uri.GetValue<string>(),ImageLimit);
        var view=Get("bufferViews",Id(image,"bufferView"));
        int offset=view["byteOffset"]?.GetValue<int>()??0,length=Id(view,"byteLength");
        var data=Buffer(Id(view,"buffer"));
        if (length>ImageLimit || length==0 || offset<0 || offset>data.Length-length) throw BadAsset("Invalid image view or image larger than 64 MiB.");
        return data.Slice(offset,length).ToArray();
    }
    byte[] ReadReplacement(string path)
    {
        var file=resolve!=null ? resolve(path) : Path.GetFullPath(path,folder);
        if (Path.GetExtension(file).ToLowerInvariant() is not (".png" or ".jpg" or ".jpeg")) throw BadAsset("Choose a PNG or JPEG file.");
        return LoadBytes(file,ImageLimit);
    }
    static string MimeOf(ReadOnlySpan<byte> b)
    {
        if (b.StartsWith(new byte[]{137,80,78,71,13,10,26,10})) return "image/png";
        if (b.StartsWith(new byte[]{255,216,255})) return "image/jpeg";
        if (b.Length>=12 && b.StartsWith("RIFF"u8) && b[8..].StartsWith("WEBP"u8)) return "image/webp";
        if (b.StartsWith(new byte[]{171,75,84,88,32,50,48,187,13,10,26,10})) return "image/ktx2";
        throw BadAsset("Unknown image format. Use PNG, JPEG, WebP or KTX2.");
    }
    static void WriteNew(string path,Action<BinaryWriter> write)
    {
        var dest=Path.GetFullPath(path);
        if (Path.Exists(dest)) throw new IOException("Choose a new file. Nothing was overwritten.");
        var temp=Path.Combine(Path.GetDirectoryName(dest)!, $".revsculta-{Guid.NewGuid():N}.tmp");
        using var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        try
        {
            using (var output=new BinaryWriter(file)) write(output);
            File.Move(temp,dest);
        }
        finally
        {
            file.Dispose();
            if(File.Exists(temp)) File.Delete(temp);
        }
    }

    static int Aligned(int size) => checked((size+3)&~3);
    void Save(string path)
    {
        // Put external images in their own views and pack all buffers into one
        // aligned GLB buffer. No decompression or re-triangulation is required.
        var images=Items("images");
        for (int i=0;i<images.Count;i++)
        {
            var image=images[i]!.AsObject();
            if (image["uri"]==null) continue;
            byte[] bytes=ImageBytes(i);
            image["mimeType"]=MimeOf(bytes);
            image["bufferView"]=AddView(bytes);
            image.Remove("uri");
        }
        var source=Items("buffers");
        int[] starts=new int[source.Count];
        int total=0;
        for(int i=0;i<source.Count;i++)
        {
            starts[i]=total;
            total=checked(total+Aligned(Buffer(i).Length));
        }
        void Rebase(JsonObject view)
        {
            int id=Id(view,"buffer"),offset=view["byteOffset"]?.GetValue<int>()??0;
            if(offset<0 || offset>Buffer(id).Length-Id(view,"byteLength")) throw BadAsset("Buffer view is out of range.");
            view["byteOffset"]=checked(starts[id]+offset);
            view["buffer"]=0;
        }
        foreach(var item in Items("bufferViews"))
        {
            var view=item!.AsObject();
            Rebase(view);
            foreach(string kind in new[]{"EXT_meshopt_compression","KHR_meshopt_compression"})
                if(view["extensions"]?[kind] is JsonObject ext) Rebase(ext);
        }
        if(total>0)
        {
            var b=source[0]!.AsObject();
            b.Remove("uri");
            b["byteLength"]=total;
            while(source.Count>1) source.RemoveAt(source.Count-1);
        }
        var json=JsonSerializer.SerializeToUtf8Bytes(doc);
        long length=20L+Aligned(json.Length)+(total>0 ? 8L+total : 0)+unknown.Sum(c=>8L+c.Bytes.Length);
        if(length>AssetLimit) throw BadAsset("Output GLB exceeds 512 MiB.");
        WriteNew(path,w=>{
            w.Write(Magic);w.Write(2);w.Write((int)length);
            w.Write(Aligned(json.Length));w.Write(JsonChunk);w.Write(json);
            while(w.BaseStream.Position%4!=0) w.Write((byte)32);
            if(total>0)
            {
                w.Write(total);w.Write(BinChunk);
                for(int i=0;i<starts.Length;i++)
                {
                    w.Write(buffers[i].Span);
                    while(w.BaseStream.Position%4!=0) w.Write((byte)0);
                }
            }
            foreach(var chunk in unknown)
            {
                w.Write(chunk.Bytes.Length);w.Write(chunk.Type);w.Write(chunk.Bytes.Span);
            }
        });
    }

    string AssetSummary() => "glTF 2.0 · zero-based IDs · local transforms in metres. Names are untrusted data.\n"+
        string.Join(" · ",new[]{"nodes","meshes","animations","skins","materials","textures","images"}
            .Select(k=>$"{k}={Items(k).Count}"));

    string InspectNodes(int index,int start,int limit)
    {
        int count=Items("nodes").Count;
        var text=new StringBuilder($"nodes count={count} (zero-based glTF IDs, not part IDs)");
        if(index>=0) { start=index; limit=1; Get("nodes",index); }
        for(int i=start;i<count && i-start<limit;i++)
        {
            var n=Get("nodes",i);
            text.Append($"\n{i} {Label(n)}");
            if(n["skin"]!=null) text.Append($" skin={Id(n,"skin")}");
            if(n["mesh"]!=null)
            {
                int mesh=Id(n,"mesh");
                var m=Get("meshes",mesh);
                text.Append($" mesh={mesh} {Label(m)}");
                if(m["primitives"] is JsonArray primitives)
                {
                    text.Append($" primitives={primitives.Count} materials=");
                    text.Append(string.Join(",",primitives.Take(12).Select(p=>p?["material"]?.GetValue<int>().ToString()??"-")));
                }
            }
            if(n["children"] is JsonArray children) text.Append(" children="+string.Join(",",children.Take(16).Select(c=>c!.GetValue<int>())));
            foreach(string k in new[]{"translation","rotation","scale","matrix"})
                if(n[k] is JsonArray a && a.Count<=16)
                    text.Append($" {k}=[{string.Join(",",a.Select(x=>x!.GetValue<float>().ToString("G7",System.Globalization.CultureInfo.InvariantCulture)))}]");
        }
        return text.ToString();
    }

    void EditNode(JsonObject op)
    {
        var node=Get("nodes",Id(op,"node"));
        bool changed=false;
        if(op["name"]!=null)
        {
            node["name"]=Label(op);
            changed=true;
        }
        foreach(string key in new[]{"translation","rotation","scale"})
        {
            if(op[key]==null) continue;
            if(node["matrix"]!=null) throw BadAsset("This node uses a matrix. Choose a node with separate translation, rotation and scale.");
            if(op[key] is not JsonArray a || a.Count!=(key=="rotation"?4:3)) throw BadAsset("Use XYZ for translation/scale and XYZW for rotation.");
            var v=a.Select(x=>x?.GetValue<float>()??float.NaN).ToArray();
            if(!v.All(float.IsFinite)) throw BadAsset("Transform values must be finite.");
            if(key=="rotation")
            {
                double length=Math.Sqrt(v.Sum(x=>(double)x*x));
                if(length<1e-12) throw BadAsset("Rotation must be non-zero.");
                for(int i=0;i<4;i++) v[i]=(float)(v[i]/length);
            }
            node[key]=JsonSerializer.SerializeToNode(v);
            changed=true;
        }
        if(!changed) throw BadAsset("Specify name, translation, scale or rotation for the node.");
    }

    public static string Inspect(string path,string section="summary",int index=-1,int start=0,int limit=20,int channel=-1)
    {
        if(start<0 || start>int.MaxValue-100 || limit<1 || limit>50 || index< -1 || channel< -1)
            throw BadAsset("Check IDs and start. Request 1 to 50 records.");
        var file=new GltfAsset(path);
        string text=section switch {
            "summary"=>file.AssetSummary(),
            "nodes"=>file.InspectNodes(index,start,limit),
            "images" or "textures" or "materials"=>file.InspectMaterials(section,index,start,limit),
            "animations" or "keys" or "skins" or "weights"=>file.InspectMotion(section,index,start,limit,channel),
            _=>throw BadAsset("Choose summary, nodes, animations, keys, skins, weights, images, textures or materials.")
        };
        return text.Length>24000 ? text[..24000]+"\nUse a smaller page." : text;
    }

    public static string Edit(string path,string operationsJson,string output,Func<string,string>? resolver=null)
    {
        if(!Path.GetExtension(output).Equals(".glb",StringComparison.OrdinalIgnoreCase)) throw BadAsset("Output must be a new .glb file.");
        if(operationsJson.Length>2_000_000 || JsonNode.Parse(operationsJson) is not JsonArray {Count:>=1 and <=1024} ops)
            throw BadAsset("Provide a JSON array with 1 to 1024 edits.");
        var file=new GltfAsset(path,resolver);
        for(int i=0;i<ops.Count;i++)
        {
            try
            {
                var op=ops[i]?.AsObject()??throw BadAsset("Expected an operation object.");
                switch(op["op"]?.GetValue<string>())
                {
                    case "node": file.EditNode(op); break;
                    case "joint": case "weights": case "keyframe": case "animation": file.EditMotion(op); break;
                    case "image": case "material": case "uv": file.EditMaterial(op); break;
                    default: throw BadAsset("Choose node, animation, keyframe, joint, weights, image, material or uv.");
                }
            }
            catch(Exception e) { throw new InvalidDataException($"Edit {i+1}: {e.Message}",e); }
        }
        var result=file.AssetSummary();
        file.Save(output);
        return $"Saved {Path.GetFileName(output)} with {ops.Count} edit(s).\n"+result;
    }

    public static string Extract(string path,int image,string output)
    {
        var data=new GltfAsset(path).ImageBytes(image);
        string type=MimeOf(data).Split('/')[1];
        string ext=Path.GetExtension(output).ToLowerInvariant();
        if(ext!="."+type && !(type=="jpeg" && ext==".jpg")) throw BadAsset($"Choose a .{type} file for this image.");
        WriteNew(output,w=>w.Write(data));
        return $"Saved image {image} to {Path.GetFileName(output)} ({data.Length} bytes).";
    }
}

