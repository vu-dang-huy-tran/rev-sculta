using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace RevSculta;

internal sealed partial class GltfAsset
{
    Motion? motionEditor;
    string InspectMotion(string section, int index, int start, int limit, int channel) =>
        (motionEditor ??= new Motion(this)).Inspect(section, index, start, limit, channel);
    void EditMotion(JsonObject op) => (motionEditor ??= new Motion(this)).Edit(op);

    // Work on the actual glTF channels and attributes. A Sculta surface reconstruction
    // would lose the correspondence between a vertex and its skin influences.
    sealed class Motion(GltfAsset asset)
    {
        readonly Dictionary<int, Track> edits = [];
        long remaining = 384L * 1024 * 1024;
        const int MaxMorphs = 256;

        static JsonArray ArrayOf(JsonObject o, string key) =>
            o[key] as JsonArray ?? throw new InvalidDataException($"Missing {key} array.");
        static JsonObject ObjectAt(JsonObject o, string key, int index)
        {
            var array = ArrayOf(o, key);
            return (uint)index < array.Count && array[index] is JsonObject entry ? entry
                : throw new InvalidDataException($"Invalid {key} index {index}.");
        }
        static float Number(JsonNode? n)
        {
            if (n is JsonValue v && v.TryGetValue<double>(out var x) && float.IsFinite((float)x))
                return (float)x;
            throw new InvalidDataException("Expected a finite number.");
        }
        static float[] Vector(JsonObject op, string field, int length, bool rotation = false)
        {
            var a = ArrayOf(op, field);
            if (a.Count != length) throw new InvalidDataException($"{field} needs {length} components.");
            var values = a.Select(Number).ToArray();
            if (rotation)
            {
                double norm = Math.Sqrt(values.Sum(x => (double)x*x));
                if (norm < 1e-12) throw new InvalidDataException("Expected a nonzero XYZW quaternion.");
                for (int i=0; i<4; i++) values[i] = (float)(values[i]/norm);
            }
            return values;
        }
        static string F(float n) => n.ToString("G9", CultureInfo.InvariantCulture);
        static string V(IEnumerable<float> values) => "[" + string.Join(",", values.Select(F)) + "]";
        static bool Rename(JsonObject target, JsonObject op)
        {
            if (!op.ContainsKey("name")) return false;
            string? name = op["name"]?.GetValue<string>();
            if (string.IsNullOrWhiteSpace(name) || name.Length > 256 || name.Any(char.IsControl))
                throw new InvalidDataException("Use a name of 1–256 printable characters.");
            target["name"] = name;
            return true;
        }

        // Read a strided source directly. Only a track being changed is repacked.
        sealed record Track(int Index, int Count, int Size, int Type, int Width, int Stride,
            bool Normalized, ReadOnlyMemory<byte> Source, byte[]? Writable = null)
        {
            public float Read(int row, int component = 0)
            {
                var b = Source.Span[(row * Stride + component * Width)..];
                float value = Type switch
                {
                    5120 => MathF.Max(-1, (sbyte)b[0]/127f),
                    5121 => b[0]/(Normalized ? 255f : 1f),
                    5122 => MathF.Max(-1, BinaryPrimitives.ReadInt16LittleEndian(b)/32767f),
                    5123 => BinaryPrimitives.ReadUInt16LittleEndian(b)/(Normalized ? 65535f : 1f),
                    _ => BinaryPrimitives.ReadSingleLittleEndian(b)
                };
                return float.IsFinite(value) ? value : throw new InvalidDataException("Nonfinite glTF sample.");
            }
            public void Write(int row, int component, float value)
            {
                if (!float.IsFinite(value)) throw new InvalidDataException("Edited sample exceeds float range.");
                var b = Writable!.AsSpan(row * Stride + component * Width);
                switch (Type)
                {
                    case 5121: b[0] = checked((byte)value); break;
                    case 5123: BinaryPrimitives.WriteUInt16LittleEndian(b, checked((ushort)value)); break;
                    case 5126: BinaryPrimitives.WriteSingleLittleEndian(b, value); break;
                    default: throw new InvalidDataException("Unsupported editable encoding.");
                }
            }
        }

        Track Read(int id, string shape)
        {
            var a = asset.Get("accessors", id);
            if (a["sparse"] != null || a["bufferView"] == null)
                throw new InvalidDataException("Editing sparse or implicit-zero motion accessors is unsupported.");
            if (a["type"]?.GetValue<string>() != shape) throw new InvalidDataException($"Expected {shape} accessor.");
            if (edits.TryGetValue(id, out var track)) return track;
            int count = Id(a,"count"), type = Id(a,"componentType");
            int size = shape switch { "SCALAR"=>1, "VEC3"=>3, "VEC4"=>4, _=>throw new InvalidDataException() };
            int width = type switch { 5120 or 5121=>1, 5122 or 5123=>2, 5126=>4,
                _=>throw new InvalidDataException("Unsupported motion component type.") };
            bool norm = a["normalized"]?.GetValue<bool>() ?? false;
            if ((type == 5126 && norm) || (type is 5120 or 5122 && !norm))
                throw new InvalidDataException("Invalid motion normalization.");
            var view = asset.Get("bufferViews", Id(a,"bufferView"));
            if (view["extensions"]?["EXT_meshopt_compression"] != null || view["extensions"]?["KHR_meshopt_compression"] != null)
                throw new InvalidDataException("Decompress Meshopt motion data before editing.");
            var buffer = asset.Buffer(Id(view,"buffer"));
            int start = view["byteOffset"]?.GetValue<int>() ?? 0, bytes = Id(view,"byteLength");
            int offset = a["byteOffset"]?.GetValue<int>() ?? 0;
            int stride = view["byteStride"]?.GetValue<int>() ?? width * size;
            if (count < 1 || start < 0 || offset < 0 || bytes > buffer.Length - start ||
                stride < width*size || stride > 252 || stride % width != 0 ||
                offset + (count-1L)*stride + width*size > bytes)
                throw new InvalidDataException("Motion accessor exceeds its buffer view.");
            return new(id, count, size, type, width, stride, norm, buffer.Slice(start+offset, bytes-offset));
        }

        Track Copy(Track source, bool asFloat = false)
        {
            if (source.Writable != null) return source;
            int width = asFloat ? 4 : source.Width, stride = width * source.Size;
            if ((remaining -= (long)source.Count * stride) < 0)
                throw new InvalidDataException("Edited tracks exceed the 384 MiB per-file working limit.");
            var bytes = new byte[source.Count * stride];
            var a = asset.Get("accessors", source.Index).DeepClone().AsObject();
            // Optional bounds on non-time data may no longer be valid.
            a.Remove("min"); a.Remove("max"); a.Remove("byteOffset");
            if (asFloat) { a["componentType"] = 5126; a.Remove("normalized"); }
            a["bufferView"] = asset.AddView(bytes);
            int id = asset.AddAccessor(a);
            var result = new Track(id, source.Count, source.Size, asFloat ? 5126 : source.Type,
                width, stride, !asFloat && source.Normalized, bytes, bytes);
            if (asFloat && source.Type != 5126)
            {
                for (int i=0; i<source.Count; i++)
                    for (int j=0; j<source.Size; j++) result.Write(i, j, source.Read(i,j));
            }
            else if (stride == source.Stride) source.Source.Span[..bytes.Length].CopyTo(bytes);
            else for (int i=0; i<source.Count; i++)
                source.Source.Span.Slice(i*source.Stride, stride).CopyTo(bytes.AsSpan(i*stride));
            edits.Add(id, result);
            return result;
        }

        Track Times(JsonObject sampler)
        {
            var input = Read(Id(sampler,"input"),"SCALAR");
            return input.Type == 5126 ? input : throw new InvalidDataException("Animation time must be FLOAT.");
        }
        static int Slots(JsonObject sampler) => sampler["interpolation"]?.GetValue<string>() switch
        {
            null or "STEP" or "LINEAR" => 1,
            "CUBICSPLINE" => 3,
            _ => throw new InvalidDataException("Unsupported sampler interpolation.")
        };
        (JsonObject Sampler, string Path, Track Times, Track Values, int Rows, int Slots)
            Channel(JsonObject clip, int index, bool edit)
        {
            var channel = ObjectAt(clip,"channels",index);
            int id = Id(channel,"sampler");
            var sampler = ObjectAt(clip,"samplers",id);
            bool shared = edit && ArrayOf(clip,"channels").Where(c => c?["sampler"]?.GetValue<int>() == id)
                .Skip(1).Any();
            if (shared)
            {
                sampler = sampler.DeepClone().AsObject();
                var samplers = ArrayOf(clip,"samplers");
                channel["sampler"] = samplers.Count;
                samplers.Add(sampler);
            }
            string path = channel["target"]?["path"]?.GetValue<string>() ?? "";
            string shape = path switch
            {
                "translation" or "scale" => "VEC3", "rotation" => "VEC4", "weights" => "SCALAR",
                _ => throw new InvalidDataException("Select a TRS or morph-weight animation channel.")
            };
            var times = Times(sampler);
            var values = Read(Id(sampler,"output"),shape);
            // A previous retime may already have copied a shared cubic output.
            // A per-channel key edit still needs its own independent bytes.
            if (shared) values = values with { Writable = null };
            int slots = Slots(sampler);
            int rows = values.Count / times.Count / slots;
            if (rows < 1 || rows > (path == "weights" ? MaxMorphs : 1) ||
                (long)rows*slots*times.Count != values.Count || values.Type != 5126 && !values.Normalized)
                throw new InvalidDataException("Invalid channel layout or more than 256 morph weights.");
            return (sampler, path, times, values, rows, slots);
        }

        void Animation(JsonObject op)
        {
            var clip = asset.Get("animations", Id(op,"animation"));
            bool renamed = Rename(clip,op);
            if (!op.ContainsKey("speed") && !op.ContainsKey("shift"))
            {
                if (!renamed) throw new InvalidDataException("Supply name, speed or shift.");
                return;
            }
            float speed = op.ContainsKey("speed") ? Number(op["speed"]) : 1;
            float shift = op.ContainsKey("shift") ? Number(op["shift"]) : 0;
            if (speed <= 0) throw new InvalidDataException("Speed must be greater than zero.");
            var retimed = new Dictionary<int, int>();
            var samplers = ArrayOf(clip,"samplers");
            var firstChannel = new Dictionary<int,int>();
            var channels = ArrayOf(clip,"channels");
            if (channels.Count > 100_000 || samplers.Count > 100_000)
                throw new InvalidDataException("Animation exceeds 100,000 channels or samplers.");
            for (int c=0; c<channels.Count; c++)
                firstChannel.TryAdd(Id(channels[c]!.AsObject(),"sampler"),c);
            for (int i=0; i<samplers.Count; i++)
            {
                var sampler = samplers[i]!.AsObject();
                int input = Id(sampler,"input");
                if (!retimed.TryGetValue(input, out int replacement))
                {
                    var times = Copy(Times(sampler));
                    float last = -1;
                    for (int k=0; k<times.Count; k++)
                    {
                        float t = times.Read(k)/speed + shift;
                        if (t < 0 || t <= last)
                            throw new InvalidDataException("Times must be nonnegative and strictly increasing.");
                        times.Write(k,0,t);
                        last = t;
                    }
                    replacement = times.Index;
                    var a = asset.Get("accessors",replacement);
                    a["min"] = new JsonArray(times.Read(0));
                    a["max"] = new JsonArray(last);
                    retimed[input] = replacement;
                }
                sampler["input"] = replacement;
                if (speed == 1 || Slots(sampler) != 3) continue;
                // glTF Hermite tangents are derivatives per second. Adjust both
                // sides of every key, keeping sampled poses unchanged.
                if (!firstChannel.TryGetValue(i,out int channel)) continue;
                var track = Channel(clip,channel,false);
                var values = Copy(track.Values,true);
                for (int k=0; k<values.Count; k++)
                    if ((k / track.Rows) % 3 != 1)
                        for (int c=0; c<values.Size; c++) values.Write(k,c,values.Read(k,c)*speed);
                sampler["output"] = values.Index;
            }
        }

        void Keyframe(JsonObject op)
        {
            var clip = asset.Get("animations", Id(op,"animation"));
            var track = Channel(clip, Id(op,"channel"), true);
            int key = Id(op,"key");
            if (key >= track.Times.Count) throw new InvalidDataException("Key index is outside the channel.");
            int first = (key * track.Slots + track.Slots/2) * track.Rows;
            int size = track.Values.Size;
            var value = Vector(op,"value",track.Rows * size,track.Path == "rotation");
            var output = Copy(track.Values,true);
            for (int i=0; i<value.Length; i++) output.Write(first+i/size,i%size,value[i]);
            track.Sampler["output"] = output.Index;
        }

        void Joint(JsonObject op)
        {
            var joints = ArrayOf(asset.Get("skins",Id(op,"skin")),"joints");
            int index = Id(op,"joint");
            if (index >= joints.Count) throw new InvalidDataException("Joint is outside the selected skin.");
            var pose = op.DeepClone().AsObject();
            pose["node"] = joints[index]!.GetValue<int>();
            asset.EditNode(pose);
        }

        (JsonObject Attr, int JointCount, Track Joints, Track Weights) SkinData(int nodeIndex, int primitive, bool edit)
        {
            var node = asset.Get("nodes",nodeIndex);
            int count = ArrayOf(asset.Get("skins",Id(node,"skin")),"joints").Count;
            int meshId = Id(node,"mesh");
            var mesh = asset.Get("meshes",meshId);
            if (edit && asset.Items("nodes").Where(n=>n?["mesh"]?.GetValue<int>() == meshId).Skip(1).Any())
            {
                var meshes = asset.Items("meshes");
                mesh = mesh.DeepClone().AsObject();
                node["mesh"] = meshes.Count;
                meshes.Add(mesh);
            }
            var p = ObjectAt(mesh,"primitives",primitive);
            var a = p["attributes"]!.AsObject();
            if (a["JOINTS_1"] != null || a["WEIGHTS_1"] != null || p["extensions"]?["KHR_draco_mesh_compression"] != null)
                throw new InvalidDataException("Use an uncompressed skin with one set of four influences.");
            var joints = Read(Id(a,"JOINTS_0"),"VEC4");
            var weights = Read(Id(a,"WEIGHTS_0"),"VEC4");
            if (joints.Type is not (5121 or 5123) || joints.Normalized ||
                !(weights.Type == 5126 || weights.Type is 5121 or 5123 && weights.Normalized) ||
                joints.Count != weights.Count || joints.Count != Id(asset.Get("accessors", Id(a,"POSITION")),"count"))
                throw new InvalidDataException("Invalid skin attributes or vertex count.");
            return (a,count,joints,weights);
        }

        void Weights(JsonObject op)
        {
            var s = SkinData(Id(op,"node"),Id(op,"primitive"),true);
            int vertex = Id(op,"vertex");
            if (vertex >= s.Joints.Count) throw new InvalidDataException("Vertex is outside the primitive.");
            var joints = ArrayOf(op,"joints");
            if (joints.Count is < 1 or > 4) throw new InvalidDataException("Use one to four joint indices.");
            var values = Vector(op,"weights",joints.Count);
            var ids = joints.Select(x=>x!.GetValue<int>()).ToArray();
            if (ids.Distinct().Count() != ids.Length || ids.Any(j=>j < 0 || j >= s.JointCount ||
                j > (s.Joints.Type == 5121 ? 255 : 65535)))
                throw new InvalidDataException("Expected distinct joint indices that fit this skin and accessor.");
            double total = values.Sum(v=>(double)v);
            if (total <= 0 || values.Any(x=>x < 0)) throw new InvalidDataException("Use nonnegative weights with a positive sum.");
            var jTrack = Copy(s.Joints);
            var wTrack = Copy(s.Weights);
            int units = wTrack.Type == 5121 ? 255 : wTrack.Type == 5123 ? 65535 : 0;
            // Rounding cumulative weights ensures quantized totals are exactly 255 or 65535.
            double cumulative = 0, previous = 0;
            for (int k=0; k<4; k++)
            {
                cumulative += k < values.Length ? values[k] : 0;
                double next = units == 0 ? cumulative / total : Math.Round(cumulative / total * units);
                float weight = (float)(next-previous);
                jTrack.Write(vertex,k,weight != 0 ? ids[k] : 0);
                wTrack.Write(vertex,k,weight);
                previous = next;
            }
            s.Attr["JOINTS_0"] = jTrack.Index;
            s.Attr["WEIGHTS_0"] = wTrack.Index;
        }

        public void Edit(JsonObject op)
        {
            switch (op["op"]?.GetValue<string>())
            {
                case "animation": Animation(op); break;
                case "keyframe": Keyframe(op); break;
                case "joint": Joint(op); break;
                case "weights": Weights(op); break;
                default: throw new InvalidDataException("Unknown motion operation.");
            }
        }

        public string Inspect(string section, int index, int start, int limit, int channel)
        {
            string Page(string title, int count, Func<int,string> line)
            {
                var text = new StringBuilder($"{title} · {count} total (zero-based)");
                if (start < 0 || limit < 1) throw new InvalidDataException("Use start >= 0 and limit >= 1.");
                for (int i=start; i<count && i-start<Math.Min(limit,100); i++)
                {
                    string row = line(i);
                    if (text.Length + row.Length > 24000)
                    {
                        text.Append($"\nContinue at start={i}.");
                        break;
                    }
                    text.Append($"\n{i}: {row}");
                }
                return text.ToString();
            }
            if (section == "animations" && index < 0)
                return Page("Animations",asset.Items("animations").Count,i=>
                {
                    var clip = asset.Get("animations",i);
                    return $"{Label(clip)} · {ArrayOf(clip,"channels").Count} channels";
                });
            if (section == "animations")
            {
                var clip = asset.Get("animations",index);
                return Page($"Animation {index} channels",ArrayOf(clip,"channels").Count,i=>
                {
                    var ch = ObjectAt(clip,"channels",i);
                    var s = ObjectAt(clip,"samplers",Id(ch,"sampler"));
                    var times = Times(s);
                    var target = ch["target"]!.AsObject();
                    string path = target["path"]?.GetValue<string>() switch
                    {
                        "translation" or "rotation" or "scale" or "weights" => target["path"]!.GetValue<string>(),
                        _ => "extension target"
                    };
                    int? node = target["node"]?.GetValue<int>();
                    string mode = Slots(s) == 3 ? "CUBICSPLINE" : (s["interpolation"]?.GetValue<string>() ?? "LINEAR");
                    return $"node {node} · {path} · {mode} · {times.Count} keys · {F(times.Read(0))}–{F(times.Read(times.Count-1))} s";
                });
            }
            if (section == "keys")
            {
                var tr = Channel(asset.Get("animations",index),channel,false);
                return Page($"Animation {index} channel {channel} {tr.Path} keys",tr.Times.Count,i=>
                {
                    int row = (i*tr.Slots + tr.Slots/2)*tr.Rows;
                    var v = tr.Values;
                    return $"{F(tr.Times.Read(i))} s · {V(Enumerable.Range(0,v.Size*tr.Rows).Select(j=>v.Read(row+j/v.Size,j%v.Size)))}";
                });
            }
            if (section == "weights")
            {
                var s = SkinData(index,channel < 0 ? 0 : channel,false);
                return Page($"Node {index}, primitive {Math.Max(0,channel)} skin vertices",s.Joints.Count,i=>
                    $"joints {V(Enumerable.Range(0,4).Select(k=>s.Joints.Read(i,k)))} weights {V(Enumerable.Range(0,4).Select(k=>s.Weights.Read(i,k)))}");
            }
            if (section != "skins") throw new InvalidDataException("Unknown motion section.");
            if (index < 0)
                return Page("Skins",asset.Items("skins").Count,i=>
                {
                    var skin = asset.Get("skins",i);
                    return $"{Label(skin)} · {ArrayOf(skin,"joints").Count} joints · skeleton node {skin["skeleton"]?.GetValue<int>().ToString() ?? "(unspecified)"}";
                });
            var joints = ArrayOf(asset.Get("skins",index),"joints");
            return Page($"Skin {index} joints (local pose, rotation XYZW)",joints.Count,i=>
            {
                int n = joints[i]!.GetValue<int>();
                var node = asset.Get("nodes",n);
                string Local(string key, int length, string fallback) =>
                    node[key] == null ? fallback : V(Vector(node,key,length));
                var pose = node["matrix"] != null ? "matrix (read-only)" :
                    $"translation {Local("translation",3,"[0,0,0]")} rotation {Local("rotation",4,"[0,0,0,1]")} scale {Local("scale",3,"[1,1,1]")}";
                return $"node {n} · {Label(node)} · {pose}";
            });
        }
    }
}
