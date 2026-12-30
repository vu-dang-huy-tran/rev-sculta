using System.Globalization;
using System.Numerics;

namespace RevSculta;

/// <summary>Compare both scenes in the same coordinate system, independent of part names and tessellation.</summary>
internal static class Comparison
{
    static string N(double x) => x == 0 ? "0" : x.ToString("G6", CultureInfo.InvariantCulture);

    readonly record struct Point(double X, double Y, double Z)
    {
        public static Point operator -(Point a, Point b) => new(a.X-b.X, a.Y-b.Y, a.Z-b.Z);
        public override string ToString() => $"({N(X)}, {N(Y)}, {N(Z)})";
    }

    public static string Describe(Model original, Settings cfg, Model result)
    {
        if (!original.Parts.Any(p => p.Include) || !result.Parts.Any(p => p.Include))
            return "Cannot compare scenes. One scene has no selected parts.";

        var source = new Scene(original, cfg.Factor(original)*cfg.Scale, cfg.YUp && !original.IsGltf, cfg.Ground);
        var target = new Scene(result, cfg.Factor(result), false, false);
        var a = source.Max-source.Min;
        var b = target.Max-target.Min;
        double Clean(double d, double span) => Math.Abs(d) <= span*1e-6 ? 0 : d;
        Point Delta(Point d) => new(Clean(d.X,a.X),Clean(d.Y,a.Y),Clean(d.Z,a.Z));

        // A shared frame preserves offsets and scale differences. Avoid scanning
        // huge models four times merely to produce an approximate silhouette.
        Mask[]? masks = null;
        if (source.Triangles+target.Triangles <= 1_000_000)
        {
            double x0 = Math.Min(source.Min.X,target.Min.X), x1 = Math.Max(source.Max.X,target.Max.X);
            double y0 = Math.Min(source.Min.Y,target.Min.Y), y1 = Math.Max(source.Max.Y,target.Max.Y);
            double z0 = Math.Min(source.Min.Z,target.Min.Z), z1 = Math.Max(source.Max.Z,target.Max.Z);
            masks = [
                new("XY", x0,x1,y0,y1), new("XZ", x0,x1,z0,z1), new("YZ", y0,y1,z0,z1),
                new("oblique", x0-y1,x1-y0,z0-(x1+y1)/2,z1-(x0+y0)/2)
            ];
        }
        source.Measure(masks,0);
        target.Measure(masks,1);
        var areaDelta = source.Area > 0 ? $" ({N(Math.Round(100*(target.Area/source.Area-1),3))} %)" : "";
        var overlaps = masks?.Select(mask => mask.Score()).Where(s => s != null).ToArray();
        string views = overlaps is { Length: > 0 }
            ? "Approximate silhouette IoU on a shared 128×128 grid · " + string.Join(", ", overlaps) + "."
            : "Silhouette comparison unavailable within rasterization limits.";
        return $"Full scene ({cfg.Unit}, X, Y, Z), original → draft, Δ = draft − original. Parts {source.Count} → {target.Count}.\n"
            + $"Dimensions {a} → {b}, Δ {Delta(b-a)}. Minimum {source.Min} → {target.Min}. Maximum {source.Max} → {target.Max}.\n"
            + $"Total triangle area {N(source.Area)} → {N(target.Area)} {cfg.Unit}²{areaDelta}. "
            + $"Surface centroid Δ {Delta(target.Centroid-source.Centroid)}.\n" + views;
    }

    sealed class Scene
    {
        readonly Model model;
        readonly double factor, ground;
        readonly bool yUp;
        public readonly Point Min, Max;
        public readonly int Count, Triangles;
        public double Area { get; private set; }
        public Point Centroid { get; private set; }

        public Scene(Model model, double factor, bool yUp, bool onGround)
        {
            this.model = model;
            this.factor = factor;
            this.yUp = yUp;
            var (min,max) = model.Bounds();
            ground = onGround ? (yUp ? min.Y : min.Z) : 0;
            Min = Transform(yUp ? new(min.X,min.Y,max.Z) : min);
            Max = Transform(yUp ? new(max.X,max.Y,min.Z) : max);
            foreach (var p in model.Parts.Where(p => p.Include))
            {
                Count++;
                Triangles += p.Indices.Count/3;
            }
        }

        Point Transform(Vector3 v) => yUp
            ? new(v.X*factor, -v.Z*factor, (v.Y-ground)*factor)
            : new(v.X*factor, v.Y*factor, (v.Z-ground)*factor);

        public void Measure(Mask[]? masks, int scene)
        {
            double sx=0, sy=0, sz=0;
            foreach (var part in model.Parts.Where(p => p.Include))
            {
                var ids = part.Indices;
                var v = part.Vertices;
                for (int i=0; i<ids.Count; i+=3)
                {
                    var a = Transform(v[ids[i]]);
                    var b = Transform(v[ids[i+1]]);
                    var c = Transform(v[ids[i+2]]);
                    var u = b-a;
                    var w = c-a;
                    double x=u.Y*w.Z-u.Z*w.Y, y=u.Z*w.X-u.X*w.Z, z=u.X*w.Y-u.Y*w.X;
                    double area = Math.Sqrt(x*x+y*y+z*z)/2;
                    Area += area;
                    sx += (a.X+b.X+c.X)*area;
                    sy += (a.Y+b.Y+c.Y)*area;
                    sz += (a.Z+b.Z+c.Z)*area;
                    if (masks == null) continue;
                    masks[0].Triangle(scene,a.X,a.Y,b.X,b.Y,c.X,c.Y);
                    masks[1].Triangle(scene,a.X,a.Z,b.X,b.Z,c.X,c.Z);
                    masks[2].Triangle(scene,a.Y,a.Z,b.Y,b.Z,c.Y,c.Z);
                    masks[3].Triangle(scene,a.X-a.Y,a.Z-(a.X+a.Y)/2,
                        b.X-b.Y,b.Z-(b.X+b.Y)/2,c.X-c.Y,c.Z-(c.X+c.Y)/2);
                }
            }
            if (Area > 0) Centroid = new(sx/(3*Area),sy/(3*Area),sz/(3*Area));
        }
    }

    // One UInt128 per scanline. A triangle fills at most 128 spans, independent
    // of their lengths. If the work budget runs out, discard the entire view.
    sealed class Mask(string name, double x0, double x1, double y0, double y1)
    {
        const int Size = 128;
        readonly UInt128[][] rows = [new UInt128[Size],new UInt128[Size]];
        int remaining = x1>x0 && y1>y0 ? 6_000_000 : -1;
        static int Pixel(double v) => Math.Clamp((int)Math.Ceiling(v-.5),0,Size);

        public void Triangle(int scene, double ax, double ay, double bx, double by, double cx, double cy)
        {
            if (remaining < 0) return;
            if (ay>by) (ax,ay,bx,by)=(bx,by,ax,ay);
            if (by>cy) (bx,by,cx,cy)=(cx,cy,bx,by);
            if (ay>by) (ax,ay,bx,by)=(bx,by,ax,ay);
            double sy = Size/(y1-y0);
            ay = (ay-y0)*sy;
            by = (by-y0)*sy;
            cy = (cy-y0)*sy;
            int first = Pixel(ay), end = Pixel(cy);
            if (first >= end || (remaining -= end-first) < 0) return;
            double sx = Size/(x1-x0);
            ax = (ax-x0)*sx;
            bx = (bx-x0)*sx;
            cx = (cx-x0)*sx;
            var mask = rows[scene];
            for (int y=first; y<end; y++)
            {
                double line = y+.5;
                int left = Pixel(ax+(cx-ax)*(line-ay)/(cy-ay));
                int right = Pixel(line<by ? ax+(bx-ax)*(line-ay)/(by-ay) : bx+(cx-bx)*(line-by)/(cy-by));
                if (left==right) continue;
                if (left>right) (left,right)=(right,left);
                mask[y] |= (UInt128.MaxValue >> (Size-(right-left))) << left;
            }
        }

        public string? Score()
        {
            if (remaining < 0) return null;
            int intersection=0, union=0;
            for (int y=0;y<Size;y++)
            {
                intersection += (int)UInt128.PopCount(rows[0][y] & rows[1][y]);
                union += (int)UInt128.PopCount(rows[0][y] | rows[1][y]);
            }
            return union == 0 ? null : $"{name} {N(Math.Round(100.0*intersection/union,2))} %";
        }
    }
}
