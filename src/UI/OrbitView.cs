using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace RevSculta;

public sealed class OrbitView : Grid
{
    readonly Viewport3D viewport = new() { IsHitTestVisible=false };
    readonly OrthographicCamera camera = new();
    readonly Model3DGroup solids = new();
    readonly Dictionary<Part,GeometryModel3D> items = [];
    Model? model;
    Point anchor;
    double azimuth, elevation, zoom;
    bool yUp;
    double extent = 1, horizontal, vertical, bottom;
    public bool Reduced { get; private set; }

    public OrbitView()
    {
        ClipToBounds = true;
        Children.Add(viewport);
        viewport.Camera = camera;
        var stage = new Model3DGroup();
        stage.Children.Add(new AmbientLight(Color.FromRgb(144,149,164)));
        stage.Children.Add(new DirectionalLight(Color.FromRgb(214,211,205),new(0.5,0.65,-1)));
        stage.Children.Add(new DirectionalLight(Color.FromRgb(113,131,150),new(-1,-0.5,-0.2)));
        stage.Children.Add(new DirectionalLight(Color.FromRgb(80,80,74),new(-0.2,-0.6,1)));
        stage.Children.Add(solids);
        viewport.Children.Add(new ModelVisual3D { Content = stage });
        SizeChanged += (_,_) => UpdateView();
        MouseDown += (_,e) =>
        {
            anchor=e.GetPosition(this);
            CaptureMouse();
            Cursor=Cursors.SizeAll;
        };
        MouseMove += (_,e) =>
        {
            if (!IsMouseCaptured) return;
            Point pt=e.GetPosition(this);
            if (e.LeftButton == MouseButtonState.Pressed)
            {
                azimuth-=(pt.X-anchor.X)*0.009;
                elevation=Math.Clamp(elevation+(pt.Y-anchor.Y)*0.009,-1.569,1.569);
            }
            else
            {
                horizontal+=(pt.X-anchor.X)*camera.Width/Math.Max(1,ActualWidth);
                vertical+=(pt.Y-anchor.Y)*camera.Width/Math.Max(1,ActualWidth);
            }
            anchor=pt;
            UpdateView();
        };
        MouseUp += (_,_) => { ReleaseMouseCapture(); Cursor=null; };
        MouseWheel += (_,e) => Zoom(Math.Pow(1.13,e.Delta/120.0));
        Reset();
    }

    public void Reset(double angle=0.56, double tilt=0.38)
    {
        azimuth=angle;
        elevation=tilt;
        zoom=1;
        horizontal=vertical=0;
        UpdateView();
    }

    public void Zoom(double factor)
    {
        zoom=Math.Clamp(zoom*factor,0.1,50);
        UpdateView();
    }

    internal static Color Tint(Part p)
    {
        var c=p.Color ?? new Vector4(.48f,.64f,.82f,1);
        return Color.FromRgb((byte)(255*c.X),(byte)(255*c.Y),(byte)(255*c.Z));
    }

    internal void Show(Model source, bool upY=false, bool reset=true)
    {
        model=source;
        items.Clear();
        solids.Children.Clear();
        int total = source.Parts.Sum(p => p.Indices.Count/3);
        int step = Math.Max(1,(total+449999)/450000);
        Reduced=step>1;
        foreach (var part in source.Parts)
        {
            var geometry = new MeshGeometry3D();
            // Separate triangle vertices give the viewer crisp mechanical edges.
            int stride = part.Indices.Count<9000 ? 1 : step;
            for (int i=0; i<part.Indices.Count; i+=3*stride)
            {
                for (int k=0;k<3;k++)
                {
                    var v=part.Vertices[part.Indices[i+k]];
                    geometry.Positions.Add(new Point3D(v.X,v.Y,v.Z));
                }
            }
            var material = new MaterialGroup();
            material.Children.Add(new DiffuseMaterial(new SolidColorBrush(Tint(part))));
            material.Children.Add(new SpecularMaterial(new SolidColorBrush(Color.FromRgb(38,40,44)),32));
            var shape = new GeometryModel3D(geometry,material) { BackMaterial=material };
            shape.Freeze();
            items.Add(part,shape);
        }
        Refresh(upY);
        if (reset) Reset();
    }

    internal void Refresh(bool upY)
    {
        if (model == null) return;
        yUp=upY && !model.IsGltf;
        solids.Children.Clear();
        foreach (var (part,shape) in items)
            if (part.Include) solids.Children.Add(shape);
        if (solids.Children.Count == 0) { InvalidateVisual(); return; }
        var (lo,hi) = model.Bounds();
        Vector3 center=(lo+hi)/2, size=hi-lo;
        extent=Math.Max(size.Length(),1e-14);
        bottom=-(yUp ? size.Y : size.Z)/(2*extent);
        var m = Matrix3D.Identity;
        m.Translate(new Vector3D(-center.X,-center.Y,-center.Z));
        m.Scale(new Vector3D(1/extent,1/extent,1/extent));
        if (yUp) m.Rotate(new System.Windows.Media.Media3D.Quaternion(new Vector3D(1,0,0),90));
        solids.Transform = new MatrixTransform3D(m);
        UpdateView();
    }

    (Vector3D eye, Vector3D right, Vector3D up) Frame()
    {
        var h=Math.Cos(elevation);
        Vector3D eye = new(Math.Sin(azimuth)*h,-Math.Cos(azimuth)*h,Math.Sin(elevation));
        Vector3D right = new(Math.Cos(azimuth),Math.Sin(azimuth),0);
        return (eye,right,Vector3D.CrossProduct(eye,right));
    }

    void UpdateView()
    {
        var (eye,right,up)=Frame();
        camera.Position = (Point3D)(eye*3-right*horizontal+up*vertical);
        camera.LookDirection = -eye;
        camera.UpDirection = up;
        camera.NearPlaneDistance = .01;
        camera.FarPlaneDistance = 10;
        camera.Width = Math.Max(1.15, 1.045*ActualWidth/Math.Max(1,ActualHeight))/zoom;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        double w=ActualWidth, h=ActualHeight;
        if (w<=0 || h<=0) return;
        var bounds = new Rect(0,0,w,h);
        dc.DrawRectangle(new LinearGradientBrush(Color.FromRgb(249,250,252), Color.FromRgb(232,237,244),90),null,bounds);
        if (solids.Children.Count == 0) return;
        var (_,right,up)=Frame();
        double k=w/camera.Width;
        Point Project(double x,double y) => new(
            w/2+k*(x*right.X+y*right.Y+horizontal),
            h/2-k*(x*up.X+y*up.Y+bottom*up.Z-vertical));
        if (Math.Abs(Math.Sin(elevation))>.08)
        {
            var fade = new LinearGradientBrush(Colors.Transparent,Colors.White,new Point(0,h*.36),new Point(0,h*.96))
                { MappingMode = BrushMappingMode.Absolute };
            dc.PushOpacityMask(fade);
            var line = new Pen(new SolidColorBrush(Color.FromArgb(92,160,176,197)),.8);
            double span = 2/zoom;
            for (int i=-36;i<=36;i++)
            {
                var s=i*span/36;
                dc.DrawLine(line,Project(-span,s),Project(span,s));
                dc.DrawLine(line,Project(s,-span),Project(s,span));
            }
            dc.Pop();
        }
        if (elevation > 0)
        {
            var shadow = new RadialGradientBrush(Color.FromArgb(78,55,67,86), Colors.Transparent);
            dc.DrawEllipse(shadow,null,Project(0,0),k*.49,k*(.045+.25*Math.Sin(elevation)));
        }
    }
}
