using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;

namespace RevSculta;

internal static class PlanarFacts
{
    static double Dot(Vector3 a, Vector3 b) =>
        (double)a.X*b.X + (double)a.Y*b.Y + (double)a.Z*b.Z;

    static string Number(double n) => n == 0 ? "0" : n.ToString("G6", CultureInfo.InvariantCulture);
    static string Point(Vector3 p, double s) => $"({Number(p.X*s)},{Number(p.Y*s)},{Number(p.Z*s)})";

    // The part has already been welded. Only shared, oppositely directed edges
    // connect triangles. Matching infinite planes alone would join distant parts.
    public static string Describe(Part p, double scale, int limit)
    {
        var ids = p.Indices;
        var vertices = p.Vertices;
        int count = ids.Count / 3;
        if (count == 0 || limit < 1 || !(scale > 0) || !double.IsFinite(scale)) return "";
        limit = Math.Min(128,limit);
        var span = p.Max - p.Min;
        double epsilon = Math.Sqrt(Dot(span,span))*3e-6;
        var parents = new int[count];
        Array.Fill(parents,-1);
        var interior = new byte[count]; // shared edges 0..2; bit 3 indicates ambiguous topology
        var table = new int[4*count+31];
        static int Next(int edge) => edge%3 == 2 ? edge-2 : edge+1;

        int Root(int n)
        {
            while (parents[n] >= 0)
            {
                if (parents[parents[n]] >= 0) parents[n] = parents[parents[n]];
                n = parents[n];
            }
            return n;
        }
        Vector3 A(int n) => vertices[ids[3*n]];
        Vector3 Cross(int n)
        {
            var a = A(n);
            return Vector3.Cross(vertices[ids[3*n+1]]-a, vertices[ids[3*n+2]]-a);
        }

        bool Join(int a,int b)
        {
            a = Root(a); b = Root(b);
            if (a == b) return true;
            var na = Cross(a); var nb = Cross(b);
            double dot = Dot(na,nb);
            double aa = Dot(na,na), bb = Dot(nb,nb);
            // Compare representative planes, so a gently curving mesh does
            // not become a single flat patch through transitive neighbour matches.
            if (dot <= 0 || dot*dot < .999999*aa*bb) return false;
            var delta = A(b)-A(a);
            if (Math.Abs(Dot(delta,na)) > epsilon*Math.Sqrt(aa) ||
                Math.Abs(Dot(delta,nb)) > epsilon*Math.Sqrt(bb)) return false;
            if (parents[a] > parents[b]) (a,b) = (b,a);
            parents[a] += parents[b];
            parents[b] = a;
            return true;
        }

        // Store only the first edge's index. Its endpoints are already in ids.
        // A negative entry indicates two or more occurrences of the same edge.
        for (int e = 0; e < ids.Count; e++)
        {
            int a = ids[e], b = ids[Next(e)];
            int slot = (int)((uint)HashCode.Combine(Math.Min(a,b), Math.Max(a,b)) % (uint)table.Length);
            while (true)
            {
                int entry = table[slot];
                if (entry == 0) { table[slot] = e+1; break; }
                int old = Math.Abs(entry)-1;
                int x = ids[old], y = ids[Next(old)];
                if ((a == y && b == x) || (a == x && b == y))
                {
                    if (entry < 0 || a == x)
                    {
                        interior[old/3] |= 8;
                        interior[e/3] |= 8;
                    }
                    else if (Join(e/3,old/3))
                    {
                        interior[old/3] |= (byte)(1 << (old%3));
                        interior[e/3] |= (byte)(1 << (e%3));
                    }
                    table[slot] = -Math.Abs(entry);
                    break;
                }
                if (++slot == table.Length) slot = 0;
            }
        }

        // Reuse the now unnecessary edge table for areas: ~21 bytes per
        // triangle at peak, independent of the number of connected patches.
        Span<double> areas = MemoryMarshal.Cast<int,double>(table.AsSpan(0,2*count));
        areas.Clear();
        double total = 0;
        for (int n=0; n<count; n++)
        {
            var normal = Cross(n);
            double area = .5*Math.Sqrt(Dot(normal,normal));
            total += area;
            areas[Root(n)] += area;
        }
        if (!(total > 0)) return "";
        var largest = new PriorityQueue<int,double>();
        for (int n=0; n<count; n++)
        {
            // Single facets in smooth tessellations rarely convey useful design intent.
            if (areas[n] < total*.0005 || (parents[n] == -1 && areas[n] < total*.01)) continue;
            largest.Enqueue(n,areas[n]);
            if (largest.Count > limit*2) largest.Dequeue();
        }
        var patches = new List<Patch>();
        while (largest.TryDequeue(out int root, out double area))
        {
            var cross = Cross(root);
            patches.Add(new Patch(root, A(root), cross/(float)Math.Sqrt(Dot(cross,cross)),area,-parents[root]));
        }
        patches.Sort((a,b) => a.Area != b.Area ? b.Area.CompareTo(a.Area) : a.Root.CompareTo(b.Root));
        if (patches.Count == 0) return "";
        Array.Clear(table,0,count);
        for (int i=0; i<patches.Count; i++) table[patches[i].Root]=i+1;
        for (int n=0; n<count; n++)
        {
            int selected = table[Root(n)];
            if (selected == 0) continue;
            var patch = patches[selected-1];
            if (!patch.Flat) continue;
            if ((interior[n]&8) != 0) patch.Boundary = null;
            for (int j=0; j<3; j++)
            {
                int edge = n*3+j;
                var vertex = vertices[ids[edge]];
                if (Math.Abs(Dot(vertex-patch.Origin,patch.Normal)) > epsilon)
                {
                    patch.Flat = false;
                    break;
                }
                patch.Min = Vector3.Min(patch.Min,vertex);
                patch.Max = Vector3.Max(patch.Max,vertex);
                if ((interior[n] & (1<<j)) == 0 && patch.Boundary is { } boundary)
                {
                    // Skip contour hints for branching, broken or extremely long outlines.
                    if (boundary.Count >= 4096 || !boundary.TryAdd(ids[edge],ids[Next(edge)]))
                        patch.Boundary = null;
                }
            }
        }
        return string.Join(Environment.NewLine, patches.Where(t => t.Flat).Take(limit).Select(t =>
            $"Plane n={Point(t.Normal,1)} min={Point(t.Min-p.Center,scale)} max={Point(t.Max-p.Center,scale)} " +
            $"area={Number(t.Area*scale*scale)} from {t.Count} " + (t.Count==1 ? "triangle" : "triangles") +
            t.Contours(p,scale)));
    }

    sealed class Patch(int root, Vector3 origin, Vector3 normal, double area, int count)
    {
        public readonly int Root = root, Count = count;
        public readonly Vector3 Origin = origin, Normal = normal;
        public readonly double Area = area;
        public bool Flat = true;
        public Vector3 Min = new(float.MaxValue), Max = new(float.MinValue);
        public Dictionary<int,int>? Boundary = new();

        // An inner loop is evidence of a recess or cutout on this face.
        // It cannot by itself establish the depth or a through-hole.
        public string Contours(Part p,double scale)
        {
            if (Boundary is not { Count: >= 6 } edges) return "";
            int outer = 0, inner = 0;
            double total = 0, largest = 0;
            var low = Vector3.Zero; var high = Vector3.Zero;
            foreach (int start in edges.Keys.ToArray())
            {
                if (!edges.ContainsKey(start)) continue;
                int current = start;
                var anchor = p.Vertices[start];
                var min = anchor; var max = anchor;
                double signed = 0;
                do
                {
                    if (!edges.Remove(current,out int next)) return "";
                    var a = p.Vertices[current]; var b = p.Vertices[next];
                    min = Vector3.Min(min,b); max = Vector3.Max(max,b);
                    signed += .5*Dot(Vector3.Cross(a-anchor,b-anchor),Normal);
                    current = next;
                } while (current != start);
                total += signed;
                if (signed > 0) outer++;
                else if (signed < 0)
                {
                    inner++;
                    if (-signed > largest) { largest = -signed; low = min; high = max; }
                }
                else return "";
            }
            if (inner == 0 || outer != 1 || Math.Abs(total-Area) > Area*.0001) return "";
            return $", inner contours={inner}, largest from {Point(low-p.Center,scale)} to {Point(high-p.Center,scale)}";
        }
    }
}
