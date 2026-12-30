using System.Numerics;
using System.Text;
using static RevSculta.Project;

namespace RevSculta;

// Order triangles by Morton code of the centroid. A query needs just one
// contiguous face range in the existing OBJ or facets list. The original
// vertex numbering and triangle winding remain unchanged.
internal static class Regions
{
    const int Page = 256;

    static int Spread(int n)
    {
        int x=n & 1023;
        x=(x | x<<16) & 0x030000ff;
        x=(x | x<<8)  & 0x0300f00f;
        x=(x | x<<4)  & 0x030c30c3;
        return (x | x<<2) & 0x09249249;
    }

    public static List<int> Order(Part part,double scale,string? output,string key,bool embedded,StringBuilder notes)
    {
        int count=part.Indices.Count/3;
        if (count<=4096 || output==null) return part.Indices;
        var points=part.Vertices;
        var ids=part.Indices;
        var size=part.Max-part.Min;
        Vector3 At(int n,int i) => points[ids[3*n+i]];
        int Cell(float x,float width) => width==0 ? 0 : Math.Clamp((int)(1024d*x/width),0,1023);
        var sorted=new long[count];
        for (int i=0;i<count;i++)
        {
            var v=((At(i,0)-part.Min)+(At(i,1)-part.Min)+(At(i,2)-part.Min))/3;
            int code=Spread(Cell(v.X,size.X)) | Spread(Cell(v.Y,size.Y))<<1 | Spread(Cell(v.Z,size.Z))<<2;
            sorted[i]=((long)code<<32) | (uint)i;
        }
        Array.Sort(sorted);
        var triangles=new List<int>(ids.Count);
        string folder=Path.Combine(output,"Bereiche",key);
        Directory.CreateDirectory(folder);
        const string header="bereich;von;bis;anzahl;x_min;y_min;z_min;x_max;y_max;z_max;oberflaeche;beispiel_dreieck";
        using var root=new StreamWriter(Path.Combine(folder,"index.csv"));
        root.WriteLine(header);
        int cell=0;
        for (int first=0; first<count;)
        {
            long prefix=sorted[first]>>56;
            int end=first+1;
            while (end<count && sorted[end]>>56==prefix) end++;
            string id="R"+(++cell).ToString("D3");
            using var pages=new StreamWriter(Path.Combine(folder,id+".csv"));
            pages.WriteLine(header);
            var low=new Vector3(float.MaxValue);
            var high=new Vector3(float.MinValue);
            double area=0;
            int block=0;
            for (int a=first; a<end; a+=Page)
            {
                int b=Math.Min(a+Page,end);
                var min=new Vector3(float.MaxValue);
                var max=new Vector3(float.MinValue);
                double surface=0;
                for (int i=a;i<b;i++)
                {
                    int face=unchecked((int)sorted[i]);
                    for (int j=0;j<3;j++)
                    {
                        var pt=At(face,j);
                        min=Vector3.Min(min,pt);
                        max=Vector3.Max(max,pt);
                        triangles.Add(ids[3*face+j]);
                    }
                    surface+=.5*Vector3.Cross(At(face,1)-At(face,0),At(face,2)-At(face,0)).Length()*scale*scale;
                }
                low=Vector3.Min(low,min);
                high=Vector3.Max(high,max);
                area+=surface;
                Write(pages,$"{id}.{++block}",a,b,min,max,surface);
            }
            Write(root,id,first,end,low,high,area);
            first=end;
        }
        notes.AppendLine();
        notes.AppendLine($"### {key}");
        notes.AppendLine($"The [spatial index](Bereiche/{key}/index.csv) lists {cell} regions. Each region has its own file. For example, see `Bereiche/{key}/R001.csv` for region R001.");
        notes.AppendLine("Each detail row covers up to 256 triangles. The `von` and `bis` columns give the first and last triangle indices, starting at zero and including both endpoints. Bounds include all three vertices of each triangle, relative to the part center before rot(), move(), and scale(). Regions can overlap. The index assumes the vertex and face order of the original generated project.");
        notes.AppendLine(embedded
            ? $"In `Modell.sculta`, the lines after `_flaechen_{key} = [` contain eight index triples each. To find triangle i, count `1 + floor(i/8)` lines from that header. The `_punkte_{key}` array holds four vertices per line, indexed from zero."
            : $"The first {points.Count} lines of `meshes/{key}.obj` list the vertices. Triangle i is on line `{points.Count+1} + i`. Its three OBJ indices refer to the corresponding vertex lines, numbered from one.");
        return triangles;

        void Write(StreamWriter writer,string id,int a,int end,Vector3 min,Vector3 max,double area)
        {
            string Coords(Vector3 v) => Triple(v-part.Center,scale);
            int f=unchecked((int)sorted[(a+end-1)/2]);
            writer.WriteLine($"{id};{a};{end-1};{end-a};{Coords(min).Replace(", ",";")};{Coords(max).Replace(", ",";")};{N(area)};({Coords(At(f,0))}) ({Coords(At(f,1))}) ({Coords(At(f,2))})");
        }
    }
}
