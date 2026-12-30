using System.Numerics;
using static RevSculta.Project;

namespace RevSculta;

// Sculta 0.4.7 bevel(all, ...) uses eight rational quadratic triangular patches.
// Shape.Recognize has already checked that every edge has two opposite incidences.
internal static class RoundedBox
{
    private readonly record struct Sample(int Corner, int I, int J, int K)
    {
        // Within a patch, all edges connect neighbouring grid points. Crossing
        // a sign plane is possible only on its border (flat faces/edge strips).
        public bool Adjacent(Sample b)
        {
            int change = Corner ^ b.Corner;
            return Math.Abs(I-b.I) <= 1 && Math.Abs(J-b.J) <= 1 && Math.Abs(K-b.K) <= 1 &&
                   ((change & 1) == 0 || I + b.I == 0) &&
                   ((change & 2) == 0 || J + b.J == 0) &&
                   ((change & 4) == 0 || K + b.K == 0);
        }
    }

    public static Shape? Recognize(Part part)
    {
        int count = part.Vertices.Count;
        int n = 1;
        while (n <= 8 && 4 * (n + 1) * (n + 2) != count) n++;
        if (n > 8 || part.Indices.Count != (2 * count - 4) * 3) return null;

        var size = part.Max - part.Min;
        float shortest = Math.Min(size.X, Math.Min(size.Y, size.Z));
        if (shortest <= 0) return null;
        // The largest distance from a vertex to the closer of two opposite
        // planes is the bevel width. Measure all three axes for float32 noise.
        var inset = Vector3.Zero;
        foreach (var v in part.Vertices)
            inset = Vector3.Max(inset, Vector3.Min(v - part.Min, part.Max - v));
        double width = ((double)inset.X + inset.Y + inset.Z) / 3;
        if (width <= 0 || width > shortest * 0.450002) return null;
        width = Math.Min(width, shortest * 0.45);
        var tolerance = Vector3.Min(new Vector3((float)width * 2e-5f),
            size * 1e-6f + Vector3.Max(Vector3.Abs(part.Min), Vector3.Abs(part.Max)) * 2e-7f);

        // Look up the expected distances from the three outer planes in a
        // single octant. The curved edges have rational weight 1/sqrt(2).
        var patch = new List<(Vector3 Inset, int I, int J, int K)>();
        double root2 = Math.Sqrt(2);
        for (int i = 0; i <= n; i++)
        for (int j = 0; j <= n - i; j++)
        {
            int k = n - i - j;
            double d = i*i + j*j + k*k + root2 * (i*j + j*k + k*i);
            float Offset(int t) => (float)(width * (1 - t * (t + root2 * (n - t)) / d));
            patch.Add((new(Offset(i), Offset(j), Offset(k)), i, j, k));
        }
        var samples = new Sample[count];
        HashSet<Sample> used = [];
        for (int index = 0; index < count; index++)
        {
            var v = part.Vertices[index];
            var lo = v - part.Min;
            var hi = part.Max - v;
            int corner = (lo.X < hi.X ? 1 : 0) | (lo.Y < hi.Y ? 2 : 0) | (lo.Z < hi.Z ? 4 : 0);
            var distance = Vector3.Min(lo, hi);
            foreach (var p in patch)
            {
                var error = Vector3.Abs(distance - p.Inset);
                if (error.X > tolerance.X || error.Y > tolerance.Y || error.Z > tolerance.Z) continue;
                samples[index] = new Sample(corner, p.I, p.J, p.K);
                if (!used.Add(samples[index])) return null;
                break;
            }
            if (used.Count != index + 1) return null;
        }
        for (int i = 0; i < part.Indices.Count; i += 3)
        {
            int a = part.Indices[i], b = part.Indices[i+1], c = part.Indices[i+2];
            if (!samples[a].Adjacent(samples[b]) || !samples[b].Adjacent(samples[c]) ||
                !samples[c].Adjacent(samples[a])) return null;
            var p = part.Vertices[a];
            var normal = Vector3.Cross(part.Vertices[b] - p, part.Vertices[c] - p);
            if (!(Vector3.Dot(normal, p - part.Center) > 0)) return null;
        }
        return new(n == 1 ? "Chamfered box" : "Rounded box",
            s => $"box({Triple(size, s)}) | bevel(all, {N(width*s)}, segs={n})");
    }
}
