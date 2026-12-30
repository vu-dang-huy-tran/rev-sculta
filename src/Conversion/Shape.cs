using System.Numerics;
using static RevSculta.Project;

namespace RevSculta;

// Accept only a closed two-layer prism with matching rims. Anything ambiguous
// stays an imported mesh, including profiles with disconnected islands.
internal sealed record Shape(string Label, Func<double,string> Code)
{
    // Tessellated CAD exports can contain millions of coplanar triangles.
    // Require complete area on every face, consistent orientation and paired
    // opposite edges before replacing them with a single native box.
    public static Shape? GriddedBox(Part p)
    {
        var d=p.Max-p.Min;
        if (d.X<=0 || d.Y<=0 || d.Z<=0 || p.Indices.Count<36) return null;
        var areas=new double[6];
        var ids=p.Indices;
        int winding=0;
        for (int i=0;i<ids.Count;i+=3)
        {
            var a=p.Vertices[ids[i]]; var b=p.Vertices[ids[i+1]]; var c=p.Vertices[ids[i+2]];
            int axis=a.X==b.X && a.X==c.X ? 0 : a.Y==b.Y && a.Y==c.Y ? 1 : a.Z==b.Z && a.Z==c.Z ? 2 : -1;
            if (axis<0 || (a[axis]!=p.Min[axis] && a[axis]!=p.Max[axis])) return null;
            int side=a[axis]==p.Max[axis] ? 1 : 0;
            double area=Vector3.Cross(b-a,c-a)[axis];
            if (!double.IsFinite(area) || area==0) return null;
            int sign=Math.Sign(area)*(side==1 ? 1 : -1);
            if (winding!=0 && winding!=sign) return null;
            winding=sign;
            areas[axis*2+side]+=.5*Math.Abs(area);
        }
        for (int i=0;i<6;i++)
        {
            double expected=(double)d[(i/2+1)%3]*d[(i/2+2)%3];
            if (Math.Abs(areas[i]-expected)>expected*1e-6) return null;
        }
        if (ids.Count%2!=0) return null;
        var edges=new long[ids.Count];
        for (int i=0;i<ids.Count;i++)
        {
            int a=ids[i], b=ids[i%3==2 ? i-2 : i+1];
            edges[i]=((long)Math.Min(a,b)<<32) | ((long)Math.Max(a,b)<<1) | (a<b ? 0L : 1L);
        }
        Array.Sort(edges);
        for (int i=0;i<edges.Length;i+=2)
            if (edges[i]%2!=0 || edges[i+1]!=edges[i]+1) return null;
        return new("Box",s=>$"box({Triple(d,s)})");
    }

    public static bool IsClosed(Part part)
    {
        var edges = new Dictionary<(int,int), (int count,int balance)>();
        for (int i = 0; i < part.Indices.Count; ++i)
        {
            int a = part.Indices[i], b = part.Indices[i%3 == 2 ? i-2 : i+1];
            var key = (Math.Min(a,b), Math.Max(a,b));
            var (count,balance) = edges.GetValueOrDefault(key);
            edges[key] = (count+1, balance + (a < b ? 1 : -1));
        }
        return edges.Values.All(e => e.count == 2 && e.balance == 0);
    }

    public static Shape? Recognize(Part part)
    {
        var size = part.Max - part.Min;
        if (part.Vertices.Count is < 6 or > 16384 ||
            size.X <= 0 || size.Y <= 0 || size.Z <= 0) return null;
        return OrientedBox.Recognize(part) ?? Prism(part, 2) ?? Prism(part, 0) ?? Prism(part, 1)
            ?? RoundedBox.Recognize(part) ?? Lathe.Recognize(part) ?? Loft.Recognize(part);
    }

    static Shape? Prism(Part p, int axis)
    {
        Vector3 Local(Vector3 v) => axis switch
        {
            0 => new(-v.Z, v.Y, v.X), 1 => new(v.X, -v.Z, v.Y), _ => v
        };
        var turn = axis switch { 0 => " | rot(0,90,0)", 1 => " | rot(-90,0,0)", _ => "" };
        var span = Vector3.Abs(Local(p.Max-p.Min));
        var h = span.Z;
        // Subtract the minimum first so both opposite faces have exactly
        // symmetric local coordinates even far from the origin.
        var verts = p.Vertices.Select(v => Local((v-p.Min)-(p.Max-p.Min)*.5f)).ToArray();
        if (verts.Any(v => Math.Abs(Math.Abs(v.Z)-h/2) > h*1e-6)) return null;
        var oval = new Dictionary<Vector2, List<Vector2>>();
        HashSet<(Vector2,Vector2)> top = [], bottom = [];
        double lower = 0, upper = 0;
        static double Cross(Vector2 a,Vector2 b) => (double)a.X*b.Y - (double)a.Y*b.X;
        static Vector2 XY(Vector3 v) => new(v.X,v.Y);
        for (int i = 0; i < p.Indices.Count; i += 3)
        {
            var a = verts[p.Indices[i]];
            var b = verts[p.Indices[i+1]];
            var c = verts[p.Indices[i+2]];
            if (a.Z == b.Z && b.Z == c.Z)
            {
                var area = Math.Abs(Cross(XY(b-a),XY(c-a)));
                if (a.Z > 0) upper += area;
                else lower += area;
                continue;
            }
            if (a.Z == c.Z) (b,c) = (c,b);
            else if (b.Z == c.Z) (a,c) = (c,a);
            var u = XY(a); var v = XY(b);
            if (a.Z != b.Z || (XY(c) != u && XY(c) != v) || u == v) return null;
            var pair = u.X < v.X || u.X == v.X && u.Y < v.Y ? (u,v) : (v,u);
            if (!(a.Z > 0 ? top : bottom).Add(pair)) return null;
            if (a.Z > 0) continue;
            if (!oval.ContainsKey(u)) oval[u] = [];
            if (!oval.ContainsKey(v)) oval[v] = [];
            oval[u].Add(v); oval[v].Add(u);
        }
        if (oval.Count is < 3 or > 512 || oval.Values.Any(l => l.Count != 2) || !top.SetEquals(bottom)) return null;
        var loops = new List<(List<Vector2> points,double area)>();
        var remaining = oval.Keys.ToHashSet();
        while (remaining.Count > 0)
        {
            var start=remaining.First();
            List<Vector2> loop=[start];
            remaining.Remove(start);
            var next=oval[start][0];
            while (next!=start)
            {
                if (!remaining.Remove(next)) return null;
                var neighbors=oval[next];
                var previous=loop[^1];
                loop.Add(next);
                next=neighbors[0]==previous ? neighbors[1] : neighbors[0];
            }
            double area=0;
            for (int i=0;i<loop.Count;i++) area+=Cross(loop[i],loop[(i+1)%loop.Count]);
            if (area<0) { loop.Reverse(); area=-area; }
            if (area<=0) return null;
            loops.Add((loop,area));
        }
        loops.Sort((a,b)=>b.area.CompareTo(a.area));
        double area2=loops[0].area-loops.Skip(1).Sum(l=>l.area);
        if (area2<=0 || Math.Abs(upper-area2)>area2*1e-5 || Math.Abs(lower-area2)>area2*1e-5) return null;
        var ring=loops[0].points;
        if (loops.Count==1 && ring.Count==4 && ring.All(v=>Math.Abs(v.X)==span.X/2 && Math.Abs(v.Y)==span.Y/2))
            return new("Box", s => $"box({Triple(p.Max-p.Min,s)})");
        var circles=loops.Select(l=>FitCircle(l.points)).ToArray();
        if (ring.Count<=128 && circles[0] is Circle outer && outer.Center==Vector2.Zero)
        {
            var rotate=outer.Angle==0 ? "" : $" | rot(0,0,{N(outer.Angle*180/Math.PI)})";
            if (loops.Count==1)
                return new("Cylinder",s=>$"cyl({N(outer.Radius*s)}, {N(h*s)}, segs={ring.Count})"+rotate+turn);
            if (loops.Count==2 && circles[1] is Circle inner && inner.Center==Vector2.Zero &&
                loops[1].points.Count==ring.Count && Math.Abs(inner.Angle-outer.Angle)<1e-6)
                return new("Pipe",s=>$"pipe({N(outer.Radius*s)}, {N(inner.Radius*s)}, {N(h*s)}, segs={ring.Count})"+rotate+turn);
        }
        if (loops.Count==1 && Lathe.Recognize(p) is Shape turned) return turned;
        return new(loops.Count==1 ? "Profile" : "Profile with holes",s=>
        {
            string Contour(int i)
            {
                var loop=loops[i].points;
                if (circles[i] is Circle c)
                    return $"kreis({N(c.Center.X*s)}, {N(c.Center.Y*s)}, {N(c.Radius*s)}, {loop.Count}, {N(c.Angle)})";
                return "["+string.Join(", ",loop.Select(v=>$"({N(v.X*s)},{N(v.Y*s)})"))+"]";
            }
            var holes=loops.Count==1 ? "" : ", holes=["+string.Join(", ",Enumerable.Range(1,loops.Count-1).Select(Contour))+"]";
            return $"extrude2d({Contour(0)}, {N(-h*s/2)}, {N(h*s/2)}{holes})"+turn;
        });
    }

    sealed record Circle(Vector2 Center,double Radius,double Angle);
    static Circle? FitCircle(List<Vector2> points)
    {
        if (points.Count<8) return null;
        var center=new Vector2(points.Average(v=>v.X),points.Average(v=>v.Y));
        double r=points.Average(p=>Vector2.Distance(p,center));
        if (r<=0) return null;
        if (center.Length()<=r*1e-6) center=Vector2.Zero;
        var start=points[0]-center;
        double angle=Math.Atan2(start.Y,start.X);
        var step=Math.Tau/points.Count;
        for (int i=0;i<points.Count;i++)
        {
            var delta=points[i]-center;
            double t=angle+i*step;
            if (Math.Abs(delta.X-r*Math.Cos(t))>r*4e-6 || Math.Abs(delta.Y-r*Math.Sin(t))>r*4e-6) return null;
        }
        angle=Math.IEEERemainder(angle,step);
        return new Circle(center,r,Math.Abs(angle)<1e-6 ? 0 : angle);
    }
}
