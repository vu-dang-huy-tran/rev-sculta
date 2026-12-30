using System.Numerics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;

namespace RevSculta;

/// <summary>Orthographic mesh preview. The UI owns the bitmap and a single worker owns the depth buffer.</summary>
internal sealed class OrbitView : Control
{
    const double DefaultAzimuth = .56, DefaultElevation = .38;
    readonly DispatcherTimer settle = new() { Interval = TimeSpan.FromMilliseconds(150) };
    readonly IBrush background = new LinearGradientBrush
    {
        StartPoint = new RelativePoint(.5, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(.5, 1, RelativeUnit.Relative),
        GradientStops = new GradientStops
        {
            new GradientStop(Color.FromRgb(250, 251, 253), 0),
            new GradientStop(Color.FromRgb(231, 237, 245), 1)
        }
    };
    readonly IBrush shadow = new RadialGradientBrush
    {
        GradientStops = new GradientStops
        {
            new GradientStop(Color.FromArgb(72, 39, 57, 84), 0),
            new GradientStop(Color.FromArgb(31, 39, 57, 84), .55),
            new GradientStop(Color.FromArgb(0, 39, 57, 84), 1)
        }
    };
    readonly Pen grid = new(new SolidColorBrush(Color.FromArgb(53, 153, 171, 196)), .8);
    readonly Pen major = new(new SolidColorBrush(Color.FromArgb(80, 153, 171, 196)), 1);

    // Geometry is immutable after import. Only capture visible parts and camera
    // values, so rendering never reads a changing selection or a UI property.
    sealed record Scene(Part[] Parts, Part? Highlight, Vector3 Center, float Diameter, float Bottom, bool Flip);
    sealed record Frame(Scene Scene, Vector3 Right, Vector3 Down, Vector3 Eye, int Width, int Height,
                        float Scale, float X, float Y, bool Interactive);
    Model? model;
    Scene? scene;
    Frame? pending, displayed;
    CancellationTokenSource? active;
    bool interacting, attached, yUp, panning;
    Rasterizer raster = new();
    WriteableBitmap? bitmap;
    IPointer? pointer;
    Point anchor;
    double azimuth = DefaultAzimuth, elevation = DefaultElevation, zoom = 1, panX, panY;

    public bool Reduced { get; private set; }
    public bool YUp
    {
        get => yUp;
        set
        {
            if (value == yUp) return;
            yUp = value;
            Show(model, scene?.Highlight);
        }
    }

    public OrbitView()
    {
        ClipToBounds = true;
        RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.LowQuality);
        settle.Tick += (_, _) => RequestFrame();
    }

    static Vector3 BaseColor(Part part) => part.Color is Vector4 c
        ? new(c.X, c.Y, c.Z) : new(.48f, .64f, .82f);

    internal static Color Tint(Part part)
    {
        var c = BaseColor(part) * 255;
        return Color.FromRgb((byte)c.X, (byte)c.Y, (byte)c.Z);
    }

    public void Show(Model? model, Part? highlight = null)
    {
        bool changed = this.model != model;
        this.model = model;
        var parts = model?.Parts.Where(p => p.Include).ToArray();
        scene = null;
        if (model != null && parts is { Length: > 0 })
        {
            var (min, max) = model.Bounds();
            var size = max - min;
            var diameter = Math.Max(size.Length(), 1e-14f);
            bool flip = YUp && !model.IsGltf;
            scene = new Scene(parts, highlight, (min + max) * .5f, diameter,
                -.5f * (flip ? size.Y : size.Z) / diameter, flip);
        }
        active?.Cancel();
        if (changed || scene == null)
        {
            displayed = null;
            Reduced = false;
            InvalidateVisual();
        }
        if (changed) Reset();
        else RequestFrame();
    }

    public void Reset()
    {
        azimuth = DefaultAzimuth;
        elevation = DefaultElevation;
        zoom = 1;
        panX = panY = 0;
        RequestFrame();
    }

    double Scale => Math.Max(1, Math.Min(Bounds.Width * .9, Bounds.Height * .94)) * zoom;
    public void Zoom(double factor) => ZoomAt(factor, new Point(Bounds.Width / 2, Bounds.Height / 2));

    void ZoomAt(double factor, Point at)
    {
        if (scene == null || !double.IsFinite(factor) || factor <= 0) return;
        double previous = Scale;
        zoom = Math.Clamp(zoom * factor, .1, 50);
        // Keep the point under the cursor fixed, even on high-resolution trackpads.
        panX += (at.X - Bounds.Width / 2) * (1 / Scale - 1 / previous);
        panY += (at.Y - Bounds.Height / 2) * (1 / Scale - 1 / previous);
        RequestFrame(true);
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (scene == null || e.Delta.Y == 0) return;
        ZoomAt(Math.Pow(1.15, Math.Clamp(e.Delta.Y, -12, 12)), e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (scene == null || pointer != null) return;
        var buttons = e.GetCurrentPoint(this).Properties;
        if (buttons.IsLeftButtonPressed && e.ClickCount == 2) Reset();
        else
        {
            panning = buttons.IsRightButtonPressed || buttons.IsMiddleButtonPressed ||
                      (e.KeyModifiers & (KeyModifiers.Shift | KeyModifiers.Control)) != 0;
            anchor = e.GetPosition(this);
            pointer = e.Pointer;
            pointer.Capture(this);
        }
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (pointer != e.Pointer) return;
        var position = e.GetPosition(this);
        var delta = position - anchor;
        anchor = position;
        if (panning)
        {
            panX += delta.X / Scale;
            panY += delta.Y / Scale;
        }
        else
        {
            azimuth -= delta.X * .009;
            elevation = Math.Clamp(elevation + delta.Y * .009, -1.569, 1.569);
        }
        RequestFrame(true);
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (e.Pointer != pointer) return;
        pointer = null;
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (pointer == e.Pointer) pointer = null;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        attached = true;
        RequestFrame();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        attached = false;
        settle.Stop();
        active?.Cancel();
        pending = displayed = null;
        bitmap?.Dispose();
        bitmap = null;
        raster = new Rasterizer();
        pointer = null;
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        RequestFrame(true);
    }

    void RequestFrame(bool interactive = false)
    {
        settle.Stop();
        pending = null;
        if (!attached || scene == null || Bounds.Width < 1 || Bounds.Height < 1) return;
        if (interactive) settle.Start();

        // Supersample settled views. Bound memory on large and high-DPI displays.
        double ratio = interactive ? 1 : Math.Max(2, TopLevel.GetTopLevel(this)?.RenderScaling ?? 1);
        ratio = Math.Min(ratio, Math.Sqrt((interactive ? 800_000 : 3_600_000) / (Bounds.Width * Bounds.Height)));
        int width = Math.Max(1, (int)Math.Round(Bounds.Width * ratio));
        int height = Math.Max(1, (int)Math.Round(Bounds.Height * ratio));
        var (s, c) = MathF.SinCos((float)azimuth);
        var (v, h) = MathF.SinCos((float)elevation);
        var right = new Vector3(c, s, 0);
        var eye = new Vector3(s * h, -c * h, v);
        var scale = (float)(Scale * ratio);
        pending = new Frame(scene, right, Vector3.Cross(right, eye), eye, width, height, scale,
            (float)(width * .5 + panX * scale), (float)(height * .5 + panY * scale), interactive);

        // Replace queued input instead of accumulating mouse events. Let a quick
        // frame finish so continuous dragging never starves the display.
        if (active == null) RenderPending();
        else if (!interacting) active.Cancel();
    }

    async void RenderPending()
    {
        while (pending is Frame frame)
        {
            pending = null;
            interacting = frame.Interactive;
            using var stop = new CancellationTokenSource();
            active = stop;
            var worker = raster;
            try
            {
                bool reduced = await Task.Run(() => worker.Paint(frame, stop.Token));
                if (stop.IsCancellationRequested || !attached) continue;
                Present(frame, worker.Pixels);
                Reduced = reduced;
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            finally { active = null; }
        }
    }

    void Present(Frame frame, int[] pixels)
    {
        var size = new PixelSize(frame.Width, frame.Height);
        if (bitmap == null || bitmap.PixelSize != size)
        {
            bitmap?.Dispose();
            bitmap = new WriteableBitmap(size, new Avalonia.Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        }
        using (var buffer = bitmap.Lock())
        {
            if (buffer.RowBytes == frame.Width * 4)
                Marshal.Copy(pixels, 0, buffer.Address, frame.Width * frame.Height);
            else
                for (int y = 0; y < frame.Height; y++)
                    Marshal.Copy(pixels, y * frame.Width, buffer.Address + y * buffer.RowBytes, frame.Width);
        }
        displayed = frame;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var area = new Rect(Bounds.Size);
        context.DrawRectangle(background, null, area);
        if (displayed is not Frame f || bitmap == null) return;
        double sx = area.Width / f.Width, sy = area.Height / f.Height;
        Point Ground(double x, double y) => new(
            sx * (f.X + f.Scale * (x * f.Right.X + y * f.Right.Y)),
            sy * (f.Y + f.Scale * (x * f.Down.X + y * f.Down.Y + f.Scene.Bottom * f.Down.Z)));

        if (Math.Abs(f.Eye.Z) > .09f)
        {
            // Powers of two keep the grid anchored to the model while zooming.
            double cell = Math.Pow(2, Math.Round(Math.Log2(46 / (f.Scale * sx))));
            double span = cell * 32;
            for (int i = -32; i <= 32; i++)
            {
                double offset = i * cell;
                var line = i % 4 == 0 ? major : grid;
                context.DrawLine(line, Ground(-span, offset), Ground(span, offset));
                context.DrawLine(line, Ground(offset, -span), Ground(offset, span));
            }
        }
        if (f.Eye.Z > 0)
            context.DrawEllipse(shadow, null, Ground(0, 0), sx * f.Scale * .5,
                sy * f.Scale * (.045 + .26 * f.Eye.Z));
        context.DrawImage(bitmap, area);
    }

    sealed class Rasterizer
    {
        public int[] Pixels { get; private set; } = [];
        float[] depth = [];
        static readonly Vector3 Key = Vector3.Normalize(new Vector3(-.5f, -.7f, .85f));
        static readonly Vector3 Fill = Vector3.Normalize(new Vector3(.9f, -.1f, .2f));
        static readonly Vector3 Half = Vector3.Normalize(Key + Vector3.UnitZ);

        public bool Paint(Frame f, CancellationToken stop)
        {
            int length = f.Width * f.Height;
            if (Pixels.Length < length)
            {
                Pixels = new int[length];
                depth = new float[length];
            }
            else Array.Clear(Pixels, 0, length);
            Array.Fill(depth, float.NegativeInfinity, 0, length);

            var center = f.Scene.Center;
            float k = f.Scale / f.Scene.Diameter;
            var origin = new Vector3(f.X - .5f, f.Y - .5f, 0);
            Vector3 Basis(Vector3 axis) => f.Scene.Flip ? new(axis.X, axis.Z, -axis.Y) : axis;
            var right = Basis(f.Right);
            var down = Basis(f.Down);
            var eye = Basis(f.Eye);
            Vector3 Project(Vector3 point)
            {
                var p = (point - center) * k;
                return new Vector3(Vector3.Dot(p, right), Vector3.Dot(p, down), Vector3.Dot(p, eye)) + origin;
            }

            // Give each small component a share of the drag preview. The settled
            // pass visits every triangle. Cap pathological overdraw in both passes.
            int total = f.Scene.Parts.Sum(p => p.Indices.Count / 3);
            int budget = f.Interactive ? 90_000 : total;
            long remaining = f.Interactive ? 16_000_000 : 160_000_000;
            bool reduced = false;
            foreach (var part in f.Scene.Parts)
            {
                stop.ThrowIfCancellationRequested();
                int count = part.Indices.Count / 3;
                if (count == 0) continue;
                int samples = Math.Min(count, 12 + (int)((long)budget * count / total));
                reduced |= samples < count;
                bool selected = part == f.Scene.Highlight;
                Vector3 color = BaseColor(part);
                if (selected) color = Vector3.Lerp(color, new Vector3(.12f, .52f, 1), .78f);
                var vertices = part.Vertices;
                var indices = part.Indices;
                for (int i = 0; i < samples; i++)
                {
                    if ((i & 511) == 0) stop.ThrowIfCancellationRequested();
                    int start = 3 * (samples == count ? i : (int)((long)i * count / samples));
                    var a = Project(vertices[indices[start]]);
                    var b = Project(vertices[indices[start + 1]]);
                    var c = Project(vertices[indices[start + 2]]);
                    if (Math.Max(a.X, Math.Max(b.X, c.X)) < 0 || Math.Min(a.X, Math.Min(b.X, c.X)) >= f.Width ||
                        Math.Max(a.Y, Math.Max(b.Y, c.Y)) < 0 || Math.Min(a.Y, Math.Min(b.Y, c.Y)) >= f.Height) continue;
                    var normal = Vector3.Cross(b - a, c - a);
                    if (Math.Abs(normal.Z) < 1e-8f) continue;
                    float dx = -normal.X / normal.Z, dy = -normal.Y / normal.Z;
                    int rgb = Shade(color, Vector3.Normalize(normal.Z < 0 ? -normal : normal), selected);

                    // Scan-convert both sides. Interpolate depth along clipped
                    // horizontal spans, without drawing hidden triangulation edges.
                    if (a.Y > b.Y) (a, b) = (b, a);
                    if (b.Y > c.Y) (b, c) = (c, b);
                    if (a.Y > b.Y) (a, b) = (b, a);
                    int top = Math.Max(0, (int)MathF.Ceiling(a.Y));
                    int bottom = Math.Min(f.Height - 1, (int)MathF.Floor(c.Y));
                    for (int y = top; y <= bottom; y++)
                    {
                        float x0 = Intersect(a, c, y);
                        float x1 = y < b.Y ? Intersect(a, b, y) : Intersect(b, c, y);
                        if (x1 < x0) (x0, x1) = (x1, x0);
                        int left = Math.Max(0, (int)MathF.Ceiling(x0 - .0001f));
                        int rightmost = Math.Min(f.Width - 1, (int)MathF.Floor(x1 + .0001f));
                        remaining -= 1 + Math.Max(0, rightmost - left + 1);
                        if (remaining < 0) return true;
                        float z = a.Z + (left - a.X) * dx + (y - a.Y) * dy;
                        int row = y * f.Width;
                        for (int j = row + left, end = row + rightmost; j <= end; j++, z += dx)
                        {
                            if (z <= depth[j]) continue;
                            depth[j] = z;
                            Pixels[j] = rgb;
                        }
                    }
                }
            }
            return reduced;
        }

        static float Intersect(Vector3 a, Vector3 b, float y) =>
            a.Y == b.Y ? a.X : a.X + (b.X - a.X) * ((y - a.Y) / (b.Y - a.Y));

        static int Shade(Vector3 color, Vector3 n, bool selected)
        {
            float diffuse = .48f + .13f * n.Z + .51f * Math.Max(0, Vector3.Dot(n, Key))
                          + .23f * Math.Max(0, Vector3.Dot(n, Fill));
            float specular = Math.Max(0, Vector3.Dot(n, Half));
            specular *= specular;
            specular *= specular;
            specular *= specular;
            specular *= specular;
            float rim = (1 - n.Z) * (1 - n.Z);
            var rgb = color * diffuse + new Vector3(.13f * specular + .045f * rim);
            if (selected) rgb += new Vector3(.08f, .22f, .4f) * (.35f + rim);
            rgb = Vector3.Min(Vector3.One, rgb) * 255;
            return unchecked((int)0xff000000) | ((int)rgb.X << 16) | ((int)rgb.Y << 8) | (int)rgb.Z;
        }
    }
}
