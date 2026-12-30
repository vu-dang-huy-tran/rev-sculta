using System.Numerics;
using static RevSculta.Project;

namespace RevSculta;

// The caller has already checked that every edge has two opposite incidences.
// Check the actual triangle strips as well as the positions. Matching circles
// alone would mistake twisted or disconnected meshes for lathed parts.
internal static class Lathe
{
    sealed class Ring(double radius, double height)
    {
        public readonly double R = radius, Z = height;
        public readonly List<int> Neighbors = [];
        public int FlatFaces;
        public double FlatArea;
        public int Annulus = -1;
    }

    public static Shape? Recognize(Part part) =>
        Fit(part, 2) ?? Fit(part, 0) ?? Fit(part, 1);

    static Shape? Fit(Part p, int axis)
    {
        Vector3 Local(Vector3 v) => axis switch
        {
            0 => new(-v.Z, v.Y, v.X), 1 => new(v.X, -v.Z, v.Y), _ => v
        };
        var turn = axis switch { 0 => " | rot(0,90,0)", 1 => " | rot(-90,0,0)", _ => "" };
        var span = Vector3.Abs(Local(p.Max-p.Min));
        if (span.X <= 0 || span.Y <= 0 || span.Z <= 0) return null;
        var vertices = p.Vertices.Select(v => Local(v-p.Center)).ToArray();
        // The centroid locates the axis even for odd-sided rings. The second
        // moments of a regular polygon recover any non-uniform XY scaling.
        double x0 = vertices.Average(v => (double)v.X), y0 = vertices.Average(v => (double)v.Y);
        double Square(double v) => v*v;
        double aspect = Math.Sqrt(vertices.Sum(v => Square(v.Y-y0)) / vertices.Sum(v => Square(v.X-x0)));
        if (!double.IsFinite(aspect) || aspect <= 0) return null;
        if (Math.Abs(aspect-1) < 3e-6) aspect = 1;
        if (Math.Abs(x0) < span.X*1e-6) x0 = 0;
        if (Math.Abs(y0) < span.Y*1e-6) y0 = 0;
        double epsR = span.X * 4e-6, epsZ = span.Z * 4e-6;
        var radius = vertices.Select(v => Math.Sqrt(Square(v.X-x0)+Square((v.Y-y0)/aspect))).ToArray();
        var ids = Enumerable.Range(0, vertices.Length).OrderBy(i => vertices[i].Z).ToArray();
        int[] ringOf = new int[ids.Length], sector = new int[ids.Length];
        List<Ring> rings = [];
        int segs = 0, outer = 0;
        for (int first = 0; first < ids.Length;)
        {
            int end = first + 1;
            double z = vertices[ids[first]].Z;
            while (end < ids.Length && vertices[ids[end]].Z-z <= epsZ) end++;
            Array.Sort(ids, first, end-first, Comparer<int>.Create((a,b) => radius[a].CompareTo(radius[b])));
            while (first < end)
            {
                int next = first + 1;
                while (next < end && radius[ids[next]]-radius[ids[first]] <= epsR) next++;
                int count = next-first;
                double r = 0;
                for (int j=first; j<next; j++)
                {
                    int i = ids[j];
                    ringOf[i] = rings.Count;
                    r += radius[i];
                    if (radius[i] > radius[outer]) outer = i;
                }
                r /= count;
                if (r <= epsR)
                {
                    if (count != 1) return null;
                    r = 0;
                }
                else
                {
                    if (count is < 6 or > 128 || segs != 0 && segs != count) return null;
                    segs = count;
                }
                rings.Add(new(r, z));
                if (rings.Count > 128) return null;
                first = next;
            }
        }
        if (segs == 0 || rings.Count < 2) return null;

        double step = Math.Tau / segs;
        double Angle(int i) => Math.Atan2((vertices[i].Y-y0)/aspect, vertices[i].X-x0);
        double phase = Math.IEEERemainder(Angle(outer),step);
        if (Math.Abs(phase) < 1e-6) phase = 0;
        var occupied = new HashSet<(int,int)>();
        for (int i=0; i<vertices.Length; i++)
        {
            double r = rings[ringOf[i]].R;
            if (r == 0) continue;
            int k = ((int)Math.Round((Angle(i)-phase)/step)+segs)%segs;
            double a = phase + step*k;
            if (Math.Abs(vertices[i].X-x0-r*Math.Cos(a)) > epsR ||
                Math.Abs((vertices[i].Y-y0)/aspect-r*Math.Sin(a)) > epsR ||
                !occupied.Add((ringOf[i],k))) return null;
            sector[i] = k;
        }
        var path = Profile(p.Indices, rings, ringOf, sector, segs, out bool closed);
        if (path == null) return null;
        var primitive = Primitive(path, closed, segs, span.Z, epsR, epsZ, out double zScale);
        if (primitive == null) return null;
        string rotation = phase == 0 ? "" : $" | rot(0,0,{N(phase*180/Math.PI)})";
        string scale = aspect == 1 && zScale == 1 ? "" : $" | scale(1,{N(aspect)},{N(zScale)})";
        string label = primitive.Label == "Sphere" && scale != "" ? "Ellipsoid" : primitive.Label;
        return new(label, s => primitive.Code(s) + rotation + scale +
            (x0 == 0 && y0 == 0 ? "" : $" | move({N(x0*s)},{N(y0*s)},0)") + turn);
    }

    static List<Ring>? Profile(List<int> indices, List<Ring> rings, int[] ringOf,
                               int[] sector, int segs, out bool closed)
    {
        closed = false;
        var bands = new Dictionary<(int,int),int[]>();
        double step = Math.Tau / segs;
        for (int i=0; i<indices.Count; i+=3)
        {
            int a = indices[i], b = indices[i+1], c = indices[i+2];
            if (ringOf[a] == ringOf[c]) (b,c) = (c,b);
            else if (ringOf[b] == ringOf[c]) (a,c) = (c,a);
            if (ringOf[a] != ringOf[b]) return null;
            int u = ringOf[a], v = ringOf[c];
            if (rings[u].Z == rings[v].Z && rings[v].R > 0)
            {
                // Flat ledges may be triangulated across several sectors.
                // Verify the whole disk or annulus by triangle count and area.
                if (u != v)
                {
                    if (rings[u].Annulus != -1 && rings[u].Annulus != v ||
                        rings[v].Annulus != -1 && rings[v].Annulus != u) return null;
                    rings[u].Annulus = v;
                    rings[v].Annulus = u;
                }
                double Side(int x, int y) =>
                    rings[ringOf[x]].R * rings[ringOf[y]].R * Math.Sin(step*(sector[y]-sector[x]));
                rings[u].FlatArea += Math.Abs(Side(a,b)+Side(b,c)+Side(c,a));
                rings[u].FlatFaces++;
                continue;
            }
            int k = sector[a], j = sector[b];
            if ((k+1)%segs != j) (j,k) = (k,j);
            if ((k+1)%segs != j) return null;
            bool pole = rings[v].R == 0;
            if (!pole && sector[c] != k && sector[c] != j) return null;
            var pair = (Math.Min(u,v), Math.Max(u,v));
            if (!bands.TryGetValue(pair, out var wedges))
            {
                rings[u].Neighbors.Add(v);
                rings[v].Neighbors.Add(u);
                bands.Add(pair, wedges = new int[segs]);
            }
            // Each sector needs one fan triangle at a pole, otherwise two
            // complementary triangles sharing one of the two diagonals.
            int bit = pole ? 16 : (u < v ? 1 : 4) * (sector[c] == k ? 1 : 2);
            if ((wedges[k] & bit) != 0) return null;
            wedges[k] |= bit;
        }
        if (bands.Values.Any(b => b.Any(w => w is not (6 or 9 or 16)))) return null;
        List<int> ends = [];
        for (int i=0; i<rings.Count; i++)
        {
            var ring = rings[i];
            bool disk = ring.FlatFaces > 0 && ring.Annulus == -1;
            if (disk || ring.Annulus >= 0)
            {
                var mate = disk ? null : rings[ring.Annulus];
                double other = mate?.R ?? 0;
                double area = segs*Math.Sin(step)*Math.Abs(ring.R*ring.R-other*other);
                if (ring.FlatFaces + (mate?.FlatFaces ?? 0) != (disk ? segs-2 : 2*segs) ||
                    Math.Abs(ring.FlatArea+(mate?.FlatArea ?? 0)-area) > area*1e-6) return null;
                if (!disk) ring.Neighbors.Add(ring.Annulus);
            }
            bool end = ring.R == 0 || disk;
            if (ring.Neighbors.Count != (end ? 1 : 2)) return null;
            if (end) ends.Add(i);
        }
        if (ends.Count is not (0 or 2)) return null;
        closed = ends.Count == 0;
        int start = closed ? 0 : ends[0], previous = -1, current = start;
        List<Ring> path = [];
        do
        {
            var r = rings[current];
            path.Add(r);
            int next = r.Neighbors.FirstOrDefault(n => n != previous, -1);
            previous = current;
            current = next;
        } while (current >= 0 && current != start && path.Count < rings.Count);
        if (path.Count != rings.Count || current != (closed ? start : -1)) return null;
        return path;
    }

    static Shape? Primitive(List<Ring> path, bool closed, int n, double height,
                            double epsR, double epsZ, out double zScale)
    {
        zScale = 1;
        int m = path.Count;
        if (!closed && path[0].R == 0 && path[^1].R == 0 && n <= 96 && m is >= 4 and <= 49)
        {
            double rz = height / 2;
            double radius = path.Max(r => r.R) / Math.Sin(Math.PI*((m-1)/2)/(m-1));
            if (path.Select((r,i) =>
            {
                double a = Math.PI*i/(m-1);
                return Math.Abs(r.R-radius*Math.Sin(a)) <= epsR && Math.Abs(r.Z+rz*Math.Cos(a)) <= epsZ;
            }).All(v => v))
            {
                if (Math.Abs(rz-radius) > epsZ) zScale = rz/radius;
                return new("Sphere", s => $"sphere({N(radius*s)}, segs={n}, rings={m-1})");
            }
        }
        if (closed && n <= 96 && m is >= 5 and <= 48)
        {
            double outer = path.Max(v => v.R);
            double major = path.Average(v => v.R), minor = outer-major;
            int first = path.FindIndex(v => v.R == outer);
            int direction = path[(first+1)%m].Z > 0 ? 1 : -1;
            if (major > minor && minor > 0 && path.Select((r,i) =>
            {
                double a = Math.Tau*(i-first)*direction/m;
                return Math.Abs(r.R-major-minor*Math.Cos(a)) <= epsR && Math.Abs(r.Z-minor*Math.Sin(a)) <= epsZ;
            }).All(v => v))
                return new("Torus", s => $"torus({N(major*s)}, {N(minor*s)}, segs={n}, rings={m})");
        }
        if (closed && m == 4)
        {
            double outer = path.Max(v => v.R), inner = path.Min(v => v.R);
            if (path.All(v => Math.Abs(Math.Abs(v.Z)-height/2) <= epsZ &&
                (Math.Abs(v.R-outer) <= epsR || Math.Abs(v.R-inner) <= epsR)) &&
                path.Select((r,i) => r.Z == path[(i+1)%m].Z ||
                    Math.Abs(r.R-path[(i+1)%m].R) <= epsR).All(v=>v))
                return new("Pipe",s=>$"pipe({N(outer*s)}, {N(inner*s)}, {N(height*s)}, segs={n})");
        }
        if (!closed)
        {
            // Omit redundant center vertices of flat end caps.
            if (path[0].R == 0 && path[0].Z == path[1].Z) path.RemoveAt(0);
            if (path[^1].R == 0 && path[^1].Z == path[^2].Z) path.RemoveAt(path.Count-1);
            if (path.Count < 2 || path[0].Z == path[^1].Z) return null;
            if (path.Count == 2)
            {
                double a = path[0].R, b = path[1].R;
                if (Math.Abs(a-b) <= epsR)
                    return new("Cylinder", s => $"cyl({N(a*s)}, {N(height*s)}, segs={n})");
                return new(a*b == 0 ? "Cone" : "Frustum",
                    s => $"cone({N(a*s)}, {N(b*s)}, {N(height*s)}, segs={n})");
            }
        }
        else path.Add(path[0]); // Sculta otherwise fills the center of the profile.
        return new("Revolved profile", s =>
        {
            var points = path.Select(r => $"({N(r.R*s)},{N(r.Z*s)})");
            return $"revolve([{string.Join(", ",points)}], segs={n})";
        });
    }
}
