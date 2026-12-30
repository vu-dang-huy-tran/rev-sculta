using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace RevSculta;

internal static partial class SurfaceReader
{
    enum Scalar { I8, U8, I16, U16, I32, U32, F32, F64 }
    sealed record Property(string Name, Scalar Type, Scalar? CountType = null);
    sealed record Element(string Name, int Count)
    {
        public List<Property> Fields { get; } = [];
    }

    static Scalar PlyType(string type) => type switch
    {
        "char" or "int8" => Scalar.I8, "uchar" or "uint8" => Scalar.U8,
        "short" or "int16" => Scalar.I16, "ushort" or "uint16" => Scalar.U16,
        "int" or "int32" => Scalar.I32, "uint" or "uint32" => Scalar.U32,
        "float" or "float32" => Scalar.F32, "double" or "float64" => Scalar.F64,
        _ => throw new InvalidDataException("Unknown PLY data type.")
    };

    static void ReadPly(Stream stream, Model model, string title)
    {
        // Read exactly through the last header newline so binary payload bytes are not buffered as text.
        string Header()
        {
            var bytes = new List<byte>();
            while (true)
            {
                if (stream.Position > 1024 * 1024) throw new InvalidDataException("The PLY header is too large.");
                int b = stream.ReadByte();
                if (b < 0) throw new EndOfStreamException();
                if (b == '\n') return Encoding.UTF8.GetString(bytes.ToArray()).Trim();
                bytes.Add((byte)b);
            }
        }
        if (Header().TrimStart('\uFEFF') != "ply") throw new InvalidDataException("Invalid PLY signature.");
        string format = "";
        var elements = new List<Element>();
        while (true)
        {
            string line = Header();
            if (line == "end_header") break;
            if (line.Length == 0) continue;
            var words = Words(line);
            switch (words[0])
            {
                case "comment" or "obj_info":
                    Comment(model, line[words[0].Length..]);
                    break;
                case "format" when words.Length == 3 && words[2] == "1.0":
                    format = words[1];
                    break;
                case "element" when words.Length == 3:
                    int count = Integer(words[2]);
                    if ((uint)count > MaxVertices || elements.Count >= 512) throw new InvalidDataException(TooLarge);
                    elements.Add(new(words[1], count));
                    break;
                case "property" when elements.Count > 0:
                    var fields = elements[^1].Fields;
                    if (fields.Count >= 1024) throw new InvalidDataException(TooLarge);
                    fields.Add(words switch
                    {
                        [_, "list", var size, var type, var name] => new Property(name, PlyType(type), PlyType(size)),
                        [_, var type, var name] => new Property(name, PlyType(type)),
                        _ => throw new InvalidDataException("Invalid PLY property.")
                    });
                    break;
                default: throw new InvalidDataException("Expected a PLY 1.0 file.");
            }
        }
        if (format is not ("ascii" or "binary_little_endian" or "binary_big_endian"))
            throw new InvalidDataException("Unknown PLY encoding.");
        if (elements.Count(e => e.Name == "vertex") != 1 || elements.Count(e => e.Name == "face") != 1 ||
            elements.FindIndex(e => e.Name == "vertex") > elements.FindIndex(e => e.Name == "face"))
            throw new InvalidDataException("A PLY mesh must list 'vertex' before 'face'. Convert point clouds to a surface mesh first.");

        using var reader = new BinaryReader(stream, Encoding.ASCII, leaveOpen: true);
        using var ascii = format == "ascii" ? TextLines(stream).GetEnumerator() : null;
        bool big = format == "binary_big_endian";
        ushort U16() => big ? BinaryPrimitives.ReverseEndianness(reader.ReadUInt16()) : reader.ReadUInt16();
        uint U32() => big ? BinaryPrimitives.ReverseEndianness(reader.ReadUInt32()) : reader.ReadUInt32();
        ulong U64() => big ? BinaryPrimitives.ReverseEndianness(reader.ReadUInt64()) : reader.ReadUInt64();
        string[] tokens = [];
        int token = 0;
        double Value(Scalar type)
        {
            if (ascii != null)
            {
                if (token >= tokens.Length || !double.TryParse(tokens[token++], NumberStyles.Float, CultureInfo.InvariantCulture, out double result))
                    throw new InvalidDataException("A numeric value in the PLY data is missing or invalid.");
                return result;
            }
            return type switch
            {
                Scalar.I8 => reader.ReadSByte(), Scalar.U8 => reader.ReadByte(),
                Scalar.I16 => unchecked((short)U16()), Scalar.U16 => U16(),
                Scalar.I32 => unchecked((int)U32()), Scalar.U32 => U32(),
                Scalar.F32 => BitConverter.UInt32BitsToSingle(U32()),
                _ => BitConverter.UInt64BitsToDouble(U64())
            };
        }
        int Index(Scalar type, int max)
        {
            double value = Value(type);
            if (!(value >= 0 && value <= max && value == Math.Truncate(value)))
                throw new InvalidDataException("Invalid index or list length in the PLY file.");
            return (int)value;
        }
        var part = AddPart(model, title);
        var face = new List<int>();
        int triangles = 0;
        foreach (var element in elements)
        {
            if (element.Fields.Count == 0) throw new InvalidDataException("A PLY element has no properties.");
            bool isPoint = element.Name == "vertex", isFace = element.Name == "face";
            if (isPoint && element.Fields.Where(f => f.CountType == null && f.Name is "x" or "y" or "z")
                .Select(f => f.Name).Distinct().Count() != 3)
                throw new InvalidDataException("PLY vertices require x, y, and z coordinates.");
            if (isFace && element.Fields.Count(f => f.CountType != null && f.Name is "vertex_indices" or "vertex_index") != 1)
                throw new InvalidDataException("The PLY mesh is missing the 'vertex_indices' list.");
            for (int i = 0; i < element.Count; i++)
            {
                if (ascii != null)
                {
                    do { if (!ascii.MoveNext()) throw new EndOfStreamException(); }
                    while (string.IsNullOrWhiteSpace(ascii.Current));
                    tokens = Words(ascii.Current);
                    token = 0;
                }
                float x = 0, y = 0, z = 0;
                face.Clear();
                foreach (var field in element.Fields)
                {
                    if (field.CountType is Scalar countType)
                    {
                        bool indices = isFace && field.Name is "vertex_indices" or "vertex_index";
                        int size = Index(countType, indices ? MaxCorners : MaxLine);
                        for (int j = 0; j < size; j++)
                            if (indices) face.Add(Index(field.Type, part.Vertices.Count - 1));
                            else Value(field.Type);
                    }
                    else
                    {
                        var value = (float)Value(field.Type);
                        switch (field.Name)
                        {
                            case "x": x = value; break;
                            case "y": y = value; break;
                            case "z": z = value; break;
                        }
                    }
                }
                if (isPoint) part.Vertices.Add(new(x, y, z));
                if (isFace) Polygon(part, face, ref triangles);
            }
        }
        if (elements.Any(e => e.Fields.Any(f => f.Name is "red" or "diffuse_red")))
            model.Warnings.Add("Vertex and face colors in the PLY file were skipped.");
    }
}
