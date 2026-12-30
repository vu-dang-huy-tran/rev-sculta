using System.Numerics;
using static RevSculta.Project;

namespace RevSculta;

internal static class OrientedBox
{
    // The three real edges meeting at corner 0 occur among its mesh neighbours.
    // Test triples rather than sorting lengths: a short face diagonal can be
    // shorter than the third edge, and cubes have no preferred principal axis.
    public static Shape? Recognize(Part part)
    {
        var points = part.Vertices;
        var indices = part.Indices;
        if (points.Count != 8 || indices.Count != 36) return null;
        var neighbours = new HashSet<int>();
        for (int i = 0; i < indices.Count; i += 3)
            if (indices[i] == 0 || indices[i+1] == 0 || indices[i+2] == 0)
                for (int j = 0; j < 3; j++)
                    if (indices[i+j] != 0) neighbours.Add(indices[i+j]);
        var candidates = neighbours.Select(i => Vector3.Normalize(points[i]-points[0])).ToArray();
        for (int i=0; i<candidates.Length-2; i++)
        for (int j=i+1; j<candidates.Length-1; j++)
        for (int k=j+1; k<candidates.Length; k++)
        {
            var x = candidates[i]; var y = candidates[j]; var z = candidates[k];
            if (Math.Abs(Vector3.Dot(x,y)) > 1e-4 || Math.Abs(Vector3.Dot(x,z)) > 1e-4 ||
                Math.Abs(Vector3.Dot(y,z)) > 1e-4) continue;

            var span = part.Max - part.Min;
            var corners = new Vector3[8];
            var ids = new int[8];
            int seen = 0;
            for (int n=0; n<8; n++)
            {
                var p = (points[n] - part.Min) - span*.5f;
                int id = (Vector3.Dot(p,x) > 0 ? 1 : 0) |
                         (Vector3.Dot(p,y) > 0 ? 2 : 0) |
                         (Vector3.Dot(p,z) > 0 ? 4 : 0);
                seen |= 1 << id;
                corners[id] = p;
                ids[n] = id;
            }
            if (seen != 255 || !ValidFaces(indices, ids)) continue;

            // Average parallel edges to reduce the effect of float quantisation.
            Vector3 Edge(int bit)
            {
                var sum = Vector3.Zero;
                for (int n=0; n<8; n++)
                    if ((n & bit) == 0) sum += corners[n | bit] - corners[n];
                return sum*.25f;
            }
            var edges = new[] { Edge(1), Edge(2), Edge(4) };
            var axes = edges.Select(Vector3.Normalize).ToArray();
            // Pick the local X most aligned to world X to stay away from gimbal lock.
            int a = Enumerable.Range(0,3).MaxBy(t => Math.Abs(axes[t].X));
            int c = Enumerable.Range(0,3).Where(t => t != a).MaxBy(t => Math.Abs(axes[t].Z));
            int b = 3-a-c;
            var width = edges[a].Length(); var depth = edges[b].Length(); var height = edges[c].Length();
            x = axes[a].X < 0 ? -axes[a] : axes[a];
            y = Vector3.Normalize(Vector3.Cross(axes[c], x));
            z = Vector3.Cross(x,y);
            if (z.Z < 0) { y = -y; z = -z; }

            // Check every corner against the actual orthogonal box, not merely
            // its bounds. This rejects skewed or tapered meshes at the same scale.
            float tolerance = Math.Min(span.Length()*3e-6f, Math.Min(width, Math.Min(depth,height))*.001f);
            var expected = new Vector3(width, depth, height)*.5f;
            if (corners.Any(p => !(Vector3.Distance(expected, Vector3.Abs(new Vector3(
                Vector3.Dot(p,x), Vector3.Dot(p,y), Vector3.Dot(p,z)))) <= tolerance))) continue;

            // Sculta applies Rz * Ry * Rx. The three unit vectors are its columns.
            static string Degrees(double angle) => Math.Abs(angle)<1e-7 ? "0" : N(angle*180/Math.PI);
            string rx = Degrees(Math.Atan2(y.Z,z.Z));
            string ry = Degrees(Math.Atan2(-x.Z,Math.Sqrt(x.X*x.X+x.Y*x.Y)));
            string rz = Degrees(Math.Atan2(x.Y,x.X));
            string rot = rx=="0" && ry=="0" && rz=="0" ? "" : $" | rot({rx}, {ry}, {rz})";
            return new Shape("Box", s => $"box({N(width*s)}, {N(depth*s)}, {N(height*s)})" + rot);
        }
        return null;
    }

    // Corner numbers encode the signs of the three local coordinates. Each side
    // fixes one bit, and its two triangles must share the same diagonal.
    static bool ValidFaces(List<int> indices, int[] ids)
    {
        var diagonals = new Dictionary<int, int>();
        for (int i=0; i<indices.Count; i+=3)
        {
            int a=ids[indices[i]], b=ids[indices[i+1]], c=ids[indices[i+2]];
            int varying=(a^b)|(a^c);
            if (varying is not (3 or 5 or 6)) return false;
            int side = varying*8 + (a & ~varying);
            int opposite = a^b^c; // the missing corner of this side
            if (!diagonals.TryGetValue(side,out var first)) diagonals.Add(side,opposite);
            else if ((first^opposite) != varying) return false;
            else diagonals[side] = -1;
        }
        return diagonals.Count == 6 && diagonals.Values.All(v => v == -1);
    }
}
