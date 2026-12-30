using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using RevSculta;

internal class Program
{
    static void Check(bool success,string what)
    {
        if (!success) throw new Exception("Test failed: "+what);
        Console.WriteLine("OK "+what);
    }
    static void Snapshot(Window window,string path,int width=1140,int height=720)
    {
        var root=(FrameworkElement)window.Content;
        Size size=new(width,height);
        root.Measure(size);
        root.Arrange(new Rect(size));
        root.UpdateLayout();
        var bitmap=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
        bitmap.Render(root);
        var encoder=new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream=File.Create(path);
        encoder.Save(stream);
    }

    [STAThread]
    static void Main()
    {
        var app=new App {ShutdownMode=ShutdownMode.OnExplicitShutdown};
        app.InitializeComponent();
        CultureInfo.DefaultThreadCurrentCulture=CultureInfo.GetCultureInfo("en-US");
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var test=RunTests();
        var frame=new DispatcherFrame();
        test.GetAwaiter().OnCompleted(()=>frame.Continue=false);
        Dispatcher.PushFrame(frame);
        test.GetAwaiter().GetResult();
    }

    static async Task RunTests()
    {
        Directory.CreateDirectory(".build");
        string dir=Directory.CreateTempSubdirectory("RevScultaChecks-").FullName;
        try
        {
            var window=new MainWindow();
            await window.LoadFile(null);
            Snapshot(window,".build/Fenster.png");
            Snapshot(window,".build/Klein.png",880,600);
            Check(window.CreateButton.IsEnabled,"Conversion enabled");
            window.ScaleInput.Text="-1";
            Check(!window.CreateButton.IsEnabled,"Invalid scale rejected");
            window.ScaleInput.Text="1,25";
            Check(window.CreateButton.IsEnabled,"Decimal comma accepted");
            var camera=Model.Open("examples/Camera.glb");
            Check(camera.Parts.Count==27,"Camera with 27 parts");
            string main=await Project.Create(camera,new Settings(),dir);
            Check(!File.ReadAllText(main).Contains("load(") && !File.ReadAllText(main).Contains("facets("),"27 native shapes without mesh fallback");
            Check(File.Exists(Path.Combine(Path.GetDirectoryName(main)!,"LLM.md")),"Parts list for the agent");
            var holder=Model.Open("examples/Halter.glb");
            string plate=await Project.Create(holder,new Settings(),dir);
            var code=File.ReadAllText(plate);
            Check(code.Contains("pipe(") && code.Contains("holes=[kreis("),"Pipe and two holes from GLB");
            var wider=code.Replace(", 4, 24,",", 5, 24,");
            Check(wider!=code && (await Engine.Run(Path.GetDirectoryName(plate)!,wider)).Ok,"Changed hole diameter to 10 mm");
            var generated=Path.Combine(dir,"schraeg.glb");
            await Engine.Run(dir,"test = box(3,5,7) | rot(12,24,36)",generated);
            Check(Model.Open(generated).Parts.Single().Shape?.Label=="Box","Rotated box");
            var dense=Path.Combine(dir,"dicht.glb");
            await Engine.Run(dir,"test = sphere(2,segs=80,rings=40)",dense);
            var detail=Model.Open(dense);
            foreach (bool embed in new[]{true,false})
            {
                string path=await Project.Create(detail,new Settings(Recognize:false,Embed:embed),dir);
                var scene=File.ReadAllText(path);
                Check(scene.Contains(embed ? "facets(" : "load("),"Detailed mesh, embedding "+embed);
                var csv=Directory.GetFiles(Path.GetDirectoryName(path)!,"index.csv",SearchOption.AllDirectories).Single();
                var pages=Directory.GetFiles(Path.GetDirectoryName(csv)!,"R*.csv");
                var counts=pages.SelectMany(f=>File.ReadLines(f).Skip(1)).Select(s=>int.Parse(s.Split(';')[3])).ToArray();
                Check(counts.Max()<=256 && counts.Sum()*3==detail.Parts.Single().Indices.Count,"Spatial regions cover all triangles");
            }
            var editor=new Editor(main);
            await editor.Evaluate();
            Snapshot(editor,".build/Editor.png");
            Check(editor.Status.Text.Contains("27 parts"),"Editor renders every part");
            editor.Code.Text=editor.Code.Text.Replace("massstab = 1","massstab = 2");
            var edited=Path.Combine(dir,"überarbeitet.glb");
            await editor.Evaluate(edited);
            var bigger=Model.Open(edited);
            var (min,max)=camera.Bounds();
            var (low,high)=bigger.Bounds();
            Check(bigger.Parts.Count==27 && ((high-low)-(max-min)*2).Length()<1e-5,"Resized dimensions and orientation after GLB export");
            var prism=Model.Open("examples/Prisma.mesh");
            Check(prism.Parts.Single().Shape?.Label=="Profile","Medit profile detected");
            var filename=await Project.Create(prism,new Settings(),dir);
            Check(File.ReadAllText(filename).Contains("extrude2d("),"Editable profile");
            Check(filename!=await Project.Create(prism,new Settings(),dir),"Existing projects preserved");
            foreach (string ext in new[]{"glb","3mf","obj","stl","step"})
            {
                var path=Path.Combine(dir,"probe."+ext);
                var result=await Engine.Run(Path.GetDirectoryName(filename)!, File.ReadAllText(filename),path);
                Check(result.Ok && new FileInfo(path).Length>20,"Export "+ext);
            }
            foreach (var (sample,count) in new Dictionary<string,int>
            {
                ["gltf-gruppen.gltf"]=2,["mesh-groups.mesh.xml"]=2, ["mesh-surfaces.mesh"]=2,
                ["mesh-volumes.mesh"]=1,["mesh-ogre.mesh"]=1, ["surface-groups.obj"]=3,
                ["surface-parts.stl"]=2,["surface-quad.ply"]=1,["surface-tetra.off"]=1,["loose.obj"]=1
            })
            {
                var m=Model.Open("tests/samples/"+sample);
                Check(m.Parts.Count==count,sample+" parts: "+m.Parts.Count);
                string script=await Project.Create(m,new Settings(),dir);
                Check(File.Exists(script),sample+" converted to Sculta");
                if (sample=="loose.obj")
                {
                    var split=m.Split();
                    Check(split.Parts.Count==2 && split.Parts.All(p=>p.Indices.Count==12),"Separate loose parts");
                    split.Parts[1].Include=false;
                    var dest=await Project.Create(split,new Settings("cm",true,1.5,true,false),dir);
                    var current=File.ReadAllText(dest);
                    Check(!current.Contains("teil002") && current.Contains("group("),"Part selection and hierarchy");
                    Check(File.ReadAllText(Path.Combine(Path.GetDirectoryName(dest)!,"Hinweise.txt")).Contains("Beide Tetraeder"),"Comments preserved");
                }
            }
        }
        finally { Directory.Delete(dir,true); }
    }
}
