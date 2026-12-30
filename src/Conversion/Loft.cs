using System.Globalization;
using System.Numerics;

namespace RevSculta;

// Called only for closed, consistently wound meshes. Restrict reconstruction
// to one strictly convex horizontal ring per level, without cap centre points.
internal static class Loft
{
    public static Shape? Recognize(Part p)
    {
        int count = p.Vertices.Count;
        if (count is < 6 or > 2048 || p.Indices.Count != (2 * count - 4) * 3) return null;
        var groups = Enumerable.Range(0,count).GroupBy(i => p.Vertices[i].Z).OrderBy(g => g.Key).ToArray();
        int levels = groups.Length, n = groups[0].Count();
        if (levels is < 2 or > 32 || n is < 3 or > 128 || groups.Any(g => g.Count() != n)) return null;
        var points = p.Vertices;
        var level = new int[count];
        for (int l = 0; l < levels; l++) foreach (int i in groups[l]) level[i] = l;
        var next = new Dictionary<int,int>();
        var above = new Dictionary<int,int>();
        var below = new Dictionary<int,int>();
        double input = 0, output = 0;
        double SixVolume(int i,int j,int k)
        {
            var a = points[i] - p.Center;
            var b = points[j] - p.Center;
            var c = points[k] - p.Center;
            return a.X*((double)b.Y*c.Z-(double)b.Z*c.Y)
                 + a.Y*((double)b.Z*c.X-(double)b.X*c.Z)
                 + a.Z*((double)b.X*c.Y-(double)b.Y*c.X);
        }
        double Cross(int i,int j,int k)
        {
            var a = points[j] - points[i];
            var b = points[k] - points[i];
            return (double)a.X*b.Y - (double)a.Y*b.X;
        }
        for (int t = 0; t < p.Indices.Count; t += 3)
        {
            int a = p.Indices[t], b = p.Indices[t+1], c = p.Indices[t+2];
            input += SixVolume(a,b,c);
            if (level[a] == level[b] && level[a] == level[c])
            {
                if (level[a] == 0 ? Cross(a,b,c) >= 0 : level[a] != levels-1 || Cross(a,b,c) <= 0) return null;
                continue;
            }
            // Orient the same-level edge counterclockwise. Each edge must
            // have exactly one incident triangle on each neighbouring span.
            if (level[b] == level[c]) (a,b,c) = (b,c,a);
            else if (level[a] == level[c]) (a,b,c) = (c,a,b);
            if (level[a] != level[b] || Math.Abs(level[a] - level[c]) != 1) return null;
            bool up = level[c] > level[a];
            if (!up) (a,b) = (b,a);
            if (!(up ? above : below).TryAdd(a,c)) return null;
            if (next.TryGetValue(a,out int old) && old != b) return null;
            next[a] = b;
        }
        if (next.Count != count || above.Count != count-n || below.Count != count-n) return null;
        var rings = new int[levels][];
        for (int l = 0; l < levels; l++)
        {
            var ring = rings[l] = new int[n];
            ring[0] = groups[l].First();
            for (int i = 1; i < n; i++) ring[i] = next[ring[i-1]];
            if (next[ring[^1]] != ring[0] || ring.Distinct().Count() != n) return null;
            foreach (int a in ring)
                foreach (int b in ring)
                    if (a != b && next[a] != b && Cross(a,next[a],b) <= 0) return null;
            if (l == 0) continue;

            var previous = rings[l-1];
            int match = -1;
            double volume = 0;
            for (int shift = 0; shift < n; shift++)
            {
                bool ok = true;
                double candidate = 0;
                for (int i = 0; i < n; i++)
                {
                    int a = previous[i], b = next[a], d = ring[(i+shift)%n], c = next[d];
                    bool ac = above[a] == c && below[d] == a;
                    if (!ac && !(above[a] == d && below[d] == b)) { ok = false; break; }
                    double ux = (double)points[b].X - points[a].X, uy = (double)points[b].Y - points[a].Y;
                    double vx = (double)points[c].X - points[d].X, vy = (double)points[c].Y - points[d].Y;
                    // Opposite edges lie in parallel Z planes. Only parallel
                    // edges give a planar quad, where both splits are exact.
                    if (ux*vx + uy*vy <= 0 || ux*vy != uy*vx) { ok = false; break; }
                    candidate += SixVolume(a,b,c) + SixVolume(a,c,d);
                }
                if (!ok) continue;
                if (match >= 0) return null;
                match = shift;
                volume = candidate;
            }
            if (match < 0) return null;
            output += volume;
            rings[l] = ring.Skip(match).Concat(ring.Take(match)).ToArray();
        }
        for (int i = 1; i < n-1; i++)
        {
            output += SixVolume(rings[0][0], rings[0][i+1], rings[0][i]);
            output += SixVolume(rings[^1][0], rings[^1][i], rings[^1][i+1]);
        }
        if (!(input > 0) || Math.Abs(output-input) > input * 1e-7) return null;
        return new Shape("Loft", s =>
        {
            string F(float x, float center) => (((double)x-center)*s).ToString("G15", CultureInfo.InvariantCulture);
            string XY(Vector3 v) => $"({F(v.X,p.Center.X)},{F(v.Y,p.Center.Y)})";
            var sections = rings.Select(r => $"({F(points[r[0]].Z,p.Center.Z)}, [{string.Join(", ", r.Select(i => XY(points[i])))}])");
            return $"loft([\n    {string.Join(",\n    ",sections)}\n  ], exact=true, align=false)";
        });
    }
}
