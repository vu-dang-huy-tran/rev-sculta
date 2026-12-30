using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;

namespace RevSculta;

// Run the packaged window on the platform backend, including the software 3D view.
internal static class DesktopCheck
{
    internal static async Task Run(Workspace home, string parent)
    {
        var dir=Directory.CreateTempSubdirectory("RevSculta-desktop-");
        var report=Directory.CreateDirectory(Path.Combine(parent,"desktop-"+Guid.NewGuid().ToString("N")));
        void Capture(Window window,string filename)
        {
            var control=(Control)window.Content!;
            var size=PixelSize.FromSize(control.Bounds.Size,1);
            using var png=new RenderTargetBitmap(size);
            png.Render(control);
            png.Save(Path.Combine(report.FullName,filename));
        }
        try
        {
            await home.LoadFile(null);
            await Task.Delay(750);
            var list=home.FindControl<ListBox>("Parts")!;
            if (list.ItemCount!=27) throw new Exception($"Expected 27 camera parts. Got {list.ItemCount}.");
            Capture(home,"desktop.png");
            var assetWindow=new AssetEditor(Path.Combine(Engine.Examples,"Camera-Motion.glb")) { ShowActivated=false,ShowInTaskbar=false };
            assetWindow.Show(home);
            await Task.Delay(750);
            Capture(assetWindow,"glb.png");
            assetWindow.Close();
            home.FindControl<OrbitView>("Viewport")!.Zoom(1.25);
            list.SelectedIndex=4;
            await Task.Delay(180);
            var file=Path.Combine(dir.FullName,"Camera-Flash.sculta");
            File.Copy(Path.Combine(Engine.Examples,"Camera-Flash.sculta"),file);
            var editor=new CodeEditor(file) { ShowActivated=false,ShowInTaskbar=false };
            editor.Show(home);
            for (int i=0;i<200 && editor.Status.Text?.Contains("27 parts")!=true;i++)
                await Task.Delay(100);
            if (editor.Status.Text?.Contains("27 parts")!=true) throw new Exception(editor.Status.Text);
            await Task.Delay(600);
            Capture(editor,"editor.png");
            string? before=editor.Code.Text;
            editor.Code.Text=before!.Replace("flash_scale = 1.2","flash_scale = 1.0");
            if (editor.Code.Text==before) throw new Exception("Flash parameter missing.");
            foreach(var ext in new[]{"glb","stl","obj","3mf","step"})
            {
                var output=Path.Combine(dir.FullName,"edited."+ext);
                await editor.Evaluate(output);
                if (!File.Exists(output) || new FileInfo(output).Length<40) throw new Exception(editor.Status.Text);
                if(ext=="glb" && Model.Open(output).Parts.Count!=27) throw new Exception("GLB round trip failed.");
            }
            editor.Code.Text=before;
            editor.Close();
            Console.WriteLine($"Desktop preview, edit and all exports passed. Images in {report.FullName}");
        }
        finally { dir.Delete(true); }
    }
}
