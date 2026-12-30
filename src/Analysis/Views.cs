using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Numerics;

namespace RevSculta;

/// <summary>Local orthographic reference views for the part descriptions.</summary>
internal static class Views
{
    const int Width = 1280, Height = 1000, TileWidth = Width/2;
    const int Header = 44, Samples = 2;

    // 64 hues × 8 saturation levels × 8 values. Permute the low bits so
    // consecutive part numbers get contrasting colours even for small sets.
    static int Colour(int index)
    {
        if (index is < 1 or > 4096) throw new ArgumentOutOfRangeException(nameof(index));
        int i = index - 1;
        double h = ((i * 25 + 38) % 64) * 6.0 / 64;
        double s = .53 + ((i * 5 + i/64 + 4) % 8) * .055;
        double v = .66 + ((i * 3 + i/512 + 4) % 8) * .042;
        int Component(int offset)
        {
            double k = (h + offset) % 6;
            return (int)Math.Round(255*v*(1 - s*Math.Clamp(Math.Min(k, 4-k), 0, 1)));
        }
        return Component(5) << 16 | Component(3) << 8 | Component(1);
    }

    public static string Hex(int index) => $"#{Colour(index):X6}";

    internal sealed class Probe(int x,int y)
    {
        public readonly int X=x,Y=y;
        public int PartNumber,Triangle;
        public Vector3 Point;
    }

    static int Paint(Part[] parts,int index,bool natural)
    {
        if (!natural) return Colour(index);
        var color=parts[index-1].Color;
        if (color==null) return 0xADB7CC;
        var v=color.Value*255;
        return ((int)v.X<<16) | ((int)v.Y<<8) | (int)v.Z;
    }

    public static void Render(Model model, Settings cfg, string path,bool natural=false,Probe? pick=null)
    {
        var parts = model.Parts.Where(p => p.Include).ToArray();
        if (parts.Length == 0) throw new InvalidDataException("Select at least one part to render the model views.");
        bool flip = cfg.YUp && !model.IsGltf;
        int rows = parts.Length <= 48 ? (parts.Length + 15)/16 : 0;
        int panel = (Height - (rows == 0 ? 0 : rows*30 + 16))/2;
        const int rule = 0xD4DCE5, ink = 0x1C2D41, secondary = 0x526880;
        var sheet = new int[Width*Height];
        Array.Fill(sheet,0xFFFFFF);
        void View(int ordinal, string label, string axes, Vector3 eye, Vector3 right)
        {
            int x = ordinal%2*TileWidth, y = ordinal/2*panel;
            Label(sheet,label,x+25,y+21,1.3f,ink);
            Label(sheet,axes,x+TileWidth-24,y+22,1.05f,secondary,true);
            Raster(sheet,parts,flip,eye,right,panel-Header,natural,pick,x,y+Header);
        }
        View(0,"Front  (−Y)","X →     Z ↑",-Vector3.UnitY,Vector3.UnitX);
        View(1,"Right  (+X)","Y →     Z ↑",Vector3.UnitX,Vector3.UnitY);
        View(2,"Top  (+Z)","X →     Y ↑",Vector3.UnitZ,Vector3.UnitX);
        View(3,"Isometric","View from  (+X, −Y, +Z)",new(1,-1,1),new(1,1,0));
        for (int i=0; i<2*panel; i++) Array.Fill(sheet,rule,i*Width+TileWidth-1,2);
        Array.Fill(sheet,rule,(panel-1)*Width,2*Width);
        if (rows > 0)
        {
            Array.Fill(sheet,rule,2*panel*Width,2*Width);
            int columns = (parts.Length + rows - 1)/rows;
            for (int i = 0; i < parts.Length; i++)
            {
                int rgb = Paint(parts,i+1,natural);
                int x = (Width - columns*78)/2 + i%columns*78 + 8;
                int y = 2*panel + 14 + i/columns*30;
                for (int row = 0; row < 20; row++)
                {
                    int inset = row switch { 0 or 19 => 2, 1 or 18 => 1, _ => 0 };
                    Array.Fill(sheet,rgb,(y+row)*Width+x+inset,20-inset*2);
                }
                Label(sheet,(i+1).ToString("D3",CultureInfo.InvariantCulture),x+27,y+5,1,ink);
            }
        }
        SavePng(sheet,path);
    }

    // The sheet has a fixed vocabulary. Draw its lettering as small polylines
    // so headless sessions need neither a window system nor installed fonts.
    // Capitals run from y=0 to the baseline at y=10.
    readonly record struct Glyph(int Advance, (int X,int Y)[][] Strokes);
    static readonly Dictionary<char,Glyph> Font = new()
    {
        [' '] = new(4, []),
        ['('] = new(5, [[(3,-1),(1,2),(0,5),(1,9),(3,12)]]),
        [')'] = new(5, [[(0,-1),(2,2),(3,5),(2,9),(0,12)]]),
        [','] = new(4, [[(1,9),(0,12)]]),
        ['+'] = new(10, [[(0,5),(8,5)],[(4,1),(4,9)]]),
        ['−'] = new(10, [[(0,5),(8,5)]]),
        ['→'] = new(12, [[(0,5),(10,5)],[(7,2),(10,5),(7,8)]]),
        ['↑'] = new(9, [[(3,10),(3,0)],[(0,3),(3,0),(6,3)]]),
        ['F'] = new(9, [[(6,0),(0,0),(0,10)],[(0,5),(5,5)]]),
        ['I'] = new(4, [[(0,0),(0,10)]]),
        ['R'] = new(10, [[(0,10),(0,0),(4,0),(6,1),(6,4),(4,5),(0,5)],[(3,5),(7,10)]]),
        ['T'] = new(10, [[(0,0),(8,0)],[(4,0),(4,10)]]),
        ['V'] = new(11, [[(0,0),(4,10),(8,0)]]),
        ['X'] = new(11, [[(0,0),(8,10)],[(0,10),(8,0)]]),
        ['Y'] = new(11, [[(0,0),(4,5),(8,0)],[(4,5),(4,10)]]),
        ['Z'] = new(10, [[(0,0),(7,0),(0,10),(7,10)]]),
        ['c'] = new(8, [[(5,4),(4,3),(2,3),(0,5),(0,8),(2,10),(4,10),(5,9)]]),
        ['e'] = new(9, [[(0,6),(6,6),(6,5),(4,3),(2,3),(0,5),(0,8),(2,10),(4,10),(6,9)]]),
        ['f'] = new(6, [[(4,0),(2,0),(1,1),(1,10)],[(0,3),(4,3)]]),
        ['g'] = new(9, [[(6,5),(4,3),(2,3),(0,5),(0,8),(2,10),(4,10),(6,8)],[(6,3),(6,11),(4,13),(2,13),(0,12)]]),
        ['h'] = new(9, [[(0,0),(0,10)],[(0,5),(2,3),(4,3),(6,5),(6,10)]]),
        ['i'] = new(4, [[(0,0),(0,0)],[(0,3),(0,10)]]),
        ['m'] = new(13, [[(0,3),(0,10)],[(0,5),(2,3),(4,3),(5,5),(5,10)],[(5,5),(7,3),(9,3),(10,5),(10,10)]]),
        ['n'] = new(9, [[(0,3),(0,10)],[(0,5),(2,3),(4,3),(6,5),(6,10)]]),
        ['o'] = new(9, [[(2,3),(4,3),(6,5),(6,8),(4,10),(2,10),(0,8),(0,5),(2,3)]]),
        ['p'] = new(9, [[(0,3),(0,13)],[(0,5),(2,3),(4,3),(6,5),(6,8),(4,10),(2,10),(0,8)]]),
        ['r'] = new(7, [[(0,3),(0,10)],[(0,5),(2,3),(4,3)]]),
        ['s'] = new(8, [[(5,4),(4,3),(1,3),(0,4),(0,5),(1,6),(4,7),(5,8),(5,9),(4,10),(1,10),(0,9)]]),
        ['t'] = new(6, [[(1,1),(1,9),(2,10),(4,10)],[(0,3),(4,3)]]),
        ['w'] = new(13, [[(0,3),(2,10),(5,4),(8,10),(10,3)]]),
        ['0'] = new(9, [[(2,0),(4,0),(6,2),(6,8),(4,10),(2,10),(0,8),(0,2),(2,0)]]),
        ['1'] = new(9, [[(0,2),(3,0),(3,10)],[(0,10),(6,10)]]),
        ['2'] = new(9, [[(0,2),(2,0),(4,0),(6,2),(6,4),(0,10),(6,10)]]),
        ['3'] = new(9, [[(0,1),(2,0),(4,0),(6,2),(6,3),(4,5),(2,5)],[(4,5),(6,7),(6,8),(4,10),(2,10),(0,9)]]),
        ['4'] = new(9, [[(5,10),(5,0),(0,7),(7,7)]]),
        ['5'] = new(9, [[(6,0),(1,0),(0,5),(2,4),(4,4),(6,6),(6,8),(4,10),(2,10),(0,9)]]),
        ['6'] = new(9, [[(5,0),(3,0),(1,2),(0,5),(0,8),(2,10),(4,10),(6,8),(6,6),(4,4),(2,4),(0,6)]]),
        ['7'] = new(9, [[(0,0),(6,0),(2,10)]]),
        ['8'] = new(9, [[(2,5),(0,3),(0,2),(2,0),(4,0),(6,2),(6,3),(4,5),(2,5),(0,7),(0,8),(2,10),(4,10),(6,8),(6,7),(4,5)]]),
        ['9'] = new(9, [[(6,4),(4,6),(2,6),(0,4),(0,2),(2,0),(4,0),(6,2),(6,5),(5,8),(3,10),(1,10)]])
    };

    static void Label(int[] sheet,string text,float x,float y,float scale,int ink,bool right=false)
    {
        if (right) x -= text.Sum(c => Font[c].Advance)*scale;
        float radius = scale*.8f;
        foreach (char c in text)
        {
            var glyph = Font[c];
            foreach (var stroke in glyph.Strokes)
            for (int i=1; i<stroke.Length; i++)
            {
                var a = new Vector2(x+stroke[i-1].X*scale, y+stroke[i-1].Y*scale);
                var b = new Vector2(x+stroke[i].X*scale, y+stroke[i].Y*scale);
                var edge = b-a;
                float len2 = edge.LengthSquared();
                for (int py=(int)Math.Min(a.Y,b.Y)-2; py<=Math.Max(a.Y,b.Y)+2; py++)
                for (int px=(int)Math.Min(a.X,b.X)-2; px<=Math.Max(a.X,b.X)+2; px++)
                {
                    // Antialias by distance to the nearest stroke on white.
                    var point = new Vector2(px,py)-a;
                    float t = len2==0 ? 0 : Math.Clamp(Vector2.Dot(point,edge)/len2,0,1);
                    float coverage = Math.Clamp(radius+.5f-(point-edge*t).Length(),0,1);
                    if (coverage==0) continue;
                    int color = 0xFFFFFF-Tint(0xFFFFFF-ink,coverage);
                    int index = py*Width+px;
                    sheet[index] = Math.Min(sheet[index],color);
                }
            }
            x += glyph.Advance*scale;
        }
    }

    // Fixed-size, opaque RGB PNG. Each chunk's CRC covers its type and payload.
    static void SavePng(int[] sheet,string path)
    {
        using var output = File.Create(path);
        output.Write([137,80,78,71,13,10,26,10]);
        void Chunk(ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
        {
            Span<byte> word = stackalloc byte[4];
            BinaryPrimitives.WriteInt32BigEndian(word,data.Length);
            output.Write(word);
            output.Write(type);
            output.Write(data);
            uint crc = uint.MaxValue;
            void Update(ReadOnlySpan<byte> bytes)
            {
                foreach (byte value in bytes)
                {
                    crc ^= value;
                    for (int bit=0; bit<8; bit++)
                        crc = (crc>>1) ^ ((crc&1)!=0 ? 0xEDB88320u : 0u);
                }
            }
            Update(type);
            Update(data);
            BinaryPrimitives.WriteUInt32BigEndian(word,~crc);
            output.Write(word);
        }
        byte[] header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header,Width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4),Height);
        header[8] = 8; // bits per channel
        header[9] = 2; // truecolor
        Chunk("IHDR"u8,header);
        Chunk("pHYs"u8,[0,0,14,196,0,0,14,196,1]); // 96 dpi (3780 pixels/m)
        using var data = new MemoryStream();
        using (var zlib = new ZLibStream(data,CompressionLevel.Optimal,leaveOpen:true))
        {
            var row = new byte[1+3*Width]; // first byte = PNG filter 0 (none)
            for (int y=0; y<Height; y++)
            {
                for (int x=0, j=1; x<Width; x++)
                {
                    int rgb = sheet[y*Width+x];
                    row[j++] = (byte)(rgb>>16);
                    row[j++] = (byte)(rgb>>8);
                    row[j++] = (byte)rgb;
                }
                zlib.Write(row);
            }
        }
        Chunk("IDAT"u8,data.GetBuffer().AsSpan(0,(int)data.Length));
        Chunk("IEND"u8,[]);
    }

    static void Raster(int[] sheet, Part[] parts, bool flip, Vector3 eye, Vector3 right, int height,
        bool natural, Probe? pick,int originX,int originY)
    {
        const int w = TileWidth * Samples;
        int h = height * Samples;
        int probeIndex=-1;
        if (pick!=null && pick.X>=originX && pick.X<originX+TileWidth && pick.Y>=originY && pick.Y<originY+height)
            probeIndex=(pick.Y-originY)*Samples*w+(pick.X-originX)*Samples;
        eye = Vector3.Normalize(eye);
        right = Vector3.Normalize(right);
        var down = Vector3.Cross(right, eye);
        var min = parts[0].Min;
        var max = parts[0].Max;
        foreach (var p in parts)
        {
            min = Vector3.Min(min,p.Min);
            max = Vector3.Max(max,p.Max);
        }
        var centre = (max + min)*.5f;
        Vector3 Project(Vector3 point)
        {
            var v = point - centre;
            if (flip) v = new(v.X, -v.Z, v.Y);
            return new(Vector3.Dot(v,right), Vector3.Dot(v,down), Vector3.Dot(v,eye));
        }
        // Fit each silhouette independently; never re-centre individual parts.
        Vector3 lo = new(float.MaxValue), hi = new(float.MinValue);
        foreach (var part in parts)
        foreach (var point in part.Vertices)
        {
            var v = Project(point);
            lo = Vector3.Min(lo,v);
            hi = Vector3.Max(hi,v);
        }
        var extent = hi-lo;
        float scale = Math.Min((w-52*Samples)/extent.X, (h-38*Samples)/extent.Y);
        if (!float.IsFinite(scale)) throw new InvalidDataException("The model has zero width and height in this view.");
        var offset = new Vector3(w*.5f-.5f, h*.5f-.5f, 0) - (lo+hi)*(.5f*scale);
        var depth = new float[w*h];
        Array.Fill(depth,float.NegativeInfinity);
        var pixels = new int[w*h];
        var owner = new ushort[w*h];
        var normals = new Vector3[w*h];
        var light = Vector3.Normalize(new Vector3(-.44f,-.58f,.78f));
        long work = 0;
        for (int index = 1; index <= parts.Length; index++)
        {
            var part = parts[index-1];
            int colour = Paint(parts,index,natural);
            var positions = new Vector3[part.Vertices.Count];
            for (int i = 0; i < positions.Length; i++)
                positions[i] = Project(part.Vertices[i])*scale + offset;
            var ids = part.Indices;
            for (int t = 0; t < ids.Count; t += 3)
            {
                var a = positions[ids[t]];
                var b = positions[ids[t+1]];
                var c = positions[ids[t+2]];
                var normal = Vector3.Cross(b-a,c-a);
                if (Math.Abs(normal.Z) < 1e-7f) continue;
                float dz = -normal.X/normal.Z;
                float dy = -normal.Y/normal.Z;
                normal = Vector3.Normalize(normal.Z < 0 ? -normal : normal);
                float lambert = Math.Max(0,Vector3.Dot(normal,light));
                float shade = .54f + .54f*lambert + .06f*normal.Z;
                int rgb = Tint(colour,shade);
                if (a.Y > b.Y) (a,b) = (b,a);
                if (b.Y > c.Y) (b,c) = (c,b);
                if (a.Y > b.Y) (a,b) = (b,a);
                int y0 = Math.Max(0, (int)Math.Ceiling(a.Y));
                int y1 = Math.Min(h-1, (int)Math.Floor(c.Y));
                for (int y = y0; y <= y1; y++)
                {
                    float x0 = Intersect(a,c,y);
                    float x1 = y < b.Y ? Intersect(a,b,y) : Intersect(b,c,y);
                    if (x1 < x0) (x0,x1) = (x1,x0);
                    int left = Math.Max(0,(int)Math.Ceiling(x0-1e-4f));
                    int end = Math.Min(w-1,(int)Math.Floor(x1+1e-4f));
                    // Bound overdraw on corrupt meshes with millions of coincident faces.
                    if ((work += end-left+1) > 400_000_000)
                        throw new InvalidDataException("Too many triangles overlap in this view. Select fewer parts.");
                    float z = a.Z + (left-a.X)*dz + (y-a.Y)*dy;
                    for (int pos = y*w + left, last = y*w + end; pos <= last; pos++, z += dz)
                    {
                        if (z <= depth[pos]) continue;
                        if (pos==probeIndex && pick!=null)
                        {
                            pick.PartNumber=index;
                            pick.Triangle=t/3;
                            var pixel=(new Vector3(pos%w,y,z)-offset)/scale;
                            pick.Point=centre+pixel.X*right+pixel.Y*down+pixel.Z*eye;
                        }
                        depth[pos] = z;
                        pixels[pos] = rgb;
                        owner[pos] = (ushort)index;
                        normals[pos] = normal;
                    }
                }
            }
        }

        // Visible creases and occlusion boundaries, without triangulation lines.
        bool Edge(int i,int j) => owner[i] != owner[j] || Vector3.Dot(normals[i],normals[j]) < .79f ||
            Math.Abs(depth[i] - depth[j]) * Math.Min(normals[i].Z,normals[j].Z) > 2.5f;
        for (int y = 0; y < height; y++)
        for (int x = 0; x < TileWidth; x++)
        {
            int r = 0, g = 0, b = 0;
            for (int sy = 0; sy < Samples; sy++)
            for (int sx = 0; sx < Samples; sx++)
            {
                int i = (y*Samples + sy)*w + x*Samples + sx;
                int rgb = 0xffffff;
                if (owner[i] != 0)
                {
                    rgb = pixels[i];
                    if (Edge(i,i-1) || Edge(i,i+1) || Edge(i,i-w) || Edge(i,i+w)) rgb = Tint(rgb,.53f);
                }
                r += rgb >> 16;
                g += (rgb >> 8) & 255;
                b += rgb & 255;
            }
            const int count = Samples*Samples;
            sheet[(originY+y)*Width+originX+x] = (r/count << 16) | (g/count << 8) | b/count;
        }
    }

    static float Intersect(Vector3 a, Vector3 b, int y) =>
        a.Y == b.Y ? a.X : a.X + (b.X-a.X)*((y-a.Y)/(b.Y-a.Y));

    static int Tint(int rgb,float factor) =>
        Math.Min(255,(int)((rgb >> 16)*factor)) << 16 |
        Math.Min(255,(int)(((rgb >> 8) & 255)*factor)) << 8 |
        Math.Min(255,(int)((rgb & 255)*factor));
}
