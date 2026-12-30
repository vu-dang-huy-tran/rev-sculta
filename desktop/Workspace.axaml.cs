using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;

namespace RevSculta;

internal sealed partial class Workspace : Window
{
    static readonly string[] UnitCodes=["mm","cm","m","in"];
    static readonly FilePickerFileType Models=new("3D models and Sculta projects")
    {
        Patterns=["*.glb","*.gltf","*.obj","*.mesh","*.mesh.xml","*.ply","*.off","*.stl","*.sculta"]
    };
    static readonly string Sample=Path.Combine(Engine.Examples,"Camera.glb");
    Model? model, original;
    bool busy;
    sealed record Row(Part Part,string Kind);

    public Workspace()
    {
        InitializeComponent();
        using var ico=typeof(Workspace).Assembly.GetManifestResourceStream("RevSculta.ico");
        if (ico!=null) Icon=new WindowIcon(ico);
        Parts.ItemTemplate=new FuncDataTemplate<Row>((r,_)=>BuildRow(r));
        Parts.SelectionChanged+=(_,_)=>RefreshView();
        Units.SelectionChanged+=(_,_)=>Refresh(true);
        Axis.SelectionChanged+=(_,_)=>{ RefreshView(); Refresh(); };
        ScaleInput.TextChanged+=(_,_)=>Refresh();
        Ground.IsCheckedChanged+=(_,_)=>Refresh();
        Recognize.IsCheckedChanged+=(_,_)=>Refresh(true);
        Embed.IsCheckedChanged+=(_,_)=>Refresh(true);
        Split.IsCheckedChanged+=async (_,_)=>await ChangeSplit();
        AddHandler(DragDrop.DragOverEvent,(_,e)=>
        {
            e.DragEffects=!busy && e.DataTransfer.TryGetFiles()?.Any()==true ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled=true;
        });
        AddHandler(DragDrop.DropEvent,async (_,e)=>
        {
            if (e.DataTransfer.TryGetFiles()?.FirstOrDefault() is IStorageFile file && file.TryGetLocalPath() is string path)
                await LoadFile(path);
        });
        KeyDown+=async (_,e)=>
        {
            if (busy) return;
            if (e.Key==Key.F && !ScaleInput.IsFocused) Viewport.Reset();
            if (e.Key==Key.O && (e.KeyModifiers & (KeyModifiers.Meta|KeyModifiers.Control))!=0)
            { e.Handled=true; await Open(); }
        };
        Closing+=(_,e)=>{ if (busy) e.Cancel=true; };
        Create.IsEnabled=false;
    }

    Control BuildRow(Row row)
    {
        var p=row.Part;
        var grid=new Grid { ColumnDefinitions=new("Auto,Auto,*,Auto"),ColumnSpacing=7 };
        var check=new CheckBox { IsChecked=p.Include, MinWidth=0,Width=23 };
        check.IsCheckedChanged+=(_,_)=> { p.Include=check.IsChecked==true; RefreshView(); Refresh(); };
        var color=new Border { Background=new SolidColorBrush(OrbitView.Tint(p)), Width=11,Height=11,CornerRadius=new(3) };
        var text=new TextBlock { Text=p.Name,TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center,FontSize=13 };
        var kind=new TextBlock { Text=row.Kind, VerticalAlignment=VerticalAlignment.Center, FontSize=11, Foreground=Brush.Parse("#5E718E") };
        Grid.SetColumn(color,1); Grid.SetColumn(text,2); Grid.SetColumn(kind,3);
        grid.Children.Add(check); grid.Children.Add(color); grid.Children.Add(text); grid.Children.Add(kind);
        var rename=new MenuItem { Header="Rename part…" };
        rename.Click+=async (_,_)=> {
            var name=await Dialogs.Rename(this,p.Name);
            if (!string.IsNullOrWhiteSpace(name)) { p.Name=name; Refresh(true); }
        };
        grid.ContextMenu=new ContextMenu { Items={rename} };
        ToolTip.SetTip(grid,$"{(p.Group+"/"+p.Name).TrimStart('/')}  ·  {p.Indices.Count/3:N0} triangles\nRight-click to rename");
        return grid;
    }

    Settings? Options()
    {
        if (!double.TryParse(ScaleInput.Text?.Trim().Replace(',','.'),NumberStyles.Float,CultureInfo.InvariantCulture,
                out var scale) || !(scale is >= 1e-6 and <= 1e6)) return null;
        return new Settings(UnitCodes[Math.Max(0,Units.SelectedIndex)],Axis.SelectedIndex==1,scale,
            Ground.IsChecked==true,Recognize.IsChecked==true,Embed.IsChecked==true);
    }

    void Report(string message)
    {
        Status.Text=message;
        ToolTip.SetTip(Status,message);
    }

    void RefreshView()
    {
        if (busy || model==null) return;
        Viewport.YUp=Axis.SelectedIndex==1;
        Viewport.Show(model,(Parts.SelectedItem as Row)?.Part);
    }

    void Refresh(bool rebuild=false)
    {
        if (busy || model==null) return;
        var cfg=Options();
        var selected=model.Parts.Where(p=>p.Include).ToArray();
        int n=selected.Length;
        Create.IsEnabled=n>0 && cfg!=null;
        var embedded=Project.Embedded(model,cfg ?? new Settings());
        bool recognize=Recognize.IsChecked==true;
        int shapes=selected.Count(p=>recognize && p.Shape!=null);
        if (rebuild)
            Parts.ItemsSource=model.Parts.Select(p=>new Row(p,recognize && p.Shape!=null ?
                p.Shape.Label : embedded.Contains(p) ? "Facets" : "OBJ")).ToList();
        PartsTitle.Text=$"Parts  {n}/{model.Parts.Count}";
        Statistics.Text=$"Vertices {selected.Sum(p=>p.Vertices.Count):N0}    ·    Triangles {selected.Sum(p=>p.Indices.Count/3):N0}";
        Summary.Text=$"Shapes {shapes}    ·    Embedded {embedded.Count}    ·    OBJ {n-shapes-embedded.Count}";
        var hint=cfg==null ? "Enter a scale between 0.000001 and 1000000." :
            n==0 ? "Select at least one part." :
            model.Warnings.Count>0 ? $"Import warnings ({model.Warnings.Count}). See File info." :
            Viewport.Reduced ? "Reduced preview. Export uses every face." : "Drop a model here or choose Open file.";
        Report(hint);
        if (cfg!=null && n>0)
        {
            var (lo,hi)=model.Bounds();
            var size=hi-lo;
            if (!model.IsGltf && cfg.YUp) (size.Y,size.Z)=(size.Z,size.Y);
            string F(float x)=>(x*cfg.Scale*cfg.Factor(model)).ToString("G6",CultureInfo.InvariantCulture);
            Dimensions.Text=$"{F(size.X)} × {F(size.Y)} × {F(size.Z)} {cfg.Unit}    ·    X × Y × Z";
            if (Source.IsVisible) Source.Text=Project.Script(model,cfg,preview:true);
        }
        else Dimensions.Text=Source.Text=hint;
    }

    void SetBusy(bool value,string? message=null)
    {
        busy=value;
        ((Control)Content!).IsEnabled=!value;
        if (message!=null) Report(message);
    }

    async Task Error(Exception ex) => await Dialogs.Show(this,"RevSculta",ex.Message);

    internal async Task LoadFile(string? path)
    {
        if (busy) return;
        if (path?.EndsWith(".sculta", StringComparison.OrdinalIgnoreCase)==true)
        {
            if (model==null) await LoadFile(null);
            try { await new CodeEditor(Path.GetFullPath(path)).ShowDialog(this); }
            catch(Exception ex) { await Error(ex); }
            return;
        }
        SetBusy(true,"Reading model…");
        try
        {
            model=original=await Task.Run(()=>Model.Open(path ?? Sample));
            AssetButton.IsEnabled=model.IsGltf;
            Split.IsChecked=Ground.IsChecked=false;
            ScaleInput.Text="1";
            Axis.SelectedIndex=model.IsGltf ? 1 : 0;
            Axis.IsEnabled=!model.IsGltf;
            Source.Text="";
            Source.IsVisible=false;
            Toggle.Content="Sculta code";
            FileTitle.Text=Path.GetFileName(model.Source)+(path==null ? "   ·   Example" : "");
            ToolTip.SetTip(FileTitle,model.Source);
        }
        catch(Exception ex) { Report("Could not read the file."); await Error(ex); }
        finally { SetBusy(false); }
        Refresh(true);
        RefreshView();
    }

    async Task ChangeSplit()
    {
        if (busy || original==null) return;
        SetBusy(true,"Finding connected faces…");
        try { model=Split.IsChecked==true ? await Task.Run(original.Split) : original; }
        catch (Exception ex) { Split.IsChecked=false; model=original; await Error(ex); }
        finally { SetBusy(false); }
        Refresh(true); RefreshView();
        if (Split.IsChecked==true && model.Parts.Count==original.Parts.Count) Report("No additional loose parts found.");
    }

    async void EditAsset(object? sender,RoutedEventArgs e)
    {
        if (busy || original?.IsGltf!=true) return;
        try { await new AssetEditor(original.Source).ShowDialog(this); }
        catch(Exception ex) { await Error(ex); }
    }

    async Task Open()
    {
        try
        {
            var files=await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions {
                Title="Open a model or Sculta project",FileTypeFilter=[Models,FilePickerFileTypes.All] });
            if (files.FirstOrDefault()?.TryGetLocalPath() is string path) await LoadFile(path);
        }
        catch(Exception ex) { await Error(ex); }
    }

    async Task<string?> Folder(string title)
    {
        var folders=await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title=title });
        return folders.FirstOrDefault()?.TryGetLocalPath();
    }

    async void CreateClicked(object? sender,RoutedEventArgs e)
    {
        if (busy || model==null || Options() is not Settings cfg) return;
        string saved;
        try
        {
            if (await Folder("Choose where to create a project") is not string dir) return;
            SetBusy(true,"Creating and validating the project…");
            saved=await Task.Run(()=>Project.Create(model,cfg,dir));
            Report("Created "+saved);
        }
        catch(Exception ex) { Report("Could not create the project."); await Error(ex); return; }
        finally { SetBusy(false); }
        await LoadFile(saved);
    }

    async void SetupClicked(object? sender,RoutedEventArgs e)
    {
        try
        {
            if (await Folder("Choose the model folder for Codex and Claude Code") is string dir)
                await Dialogs.Show(this,"MCP setup",AgentSetup.Configure(dir));
        }
        catch(Exception ex) { await Error(ex); }
    }
    async void InfoClicked(object? sender,RoutedEventArgs e)
    {
        if (model==null) return;
        await Dialogs.Show(this,"File info",model.Source+"\n\n"+string.Join("\n",model.Warnings.Distinct())+
            $"\n\nComments ({model.Comments.Count})\n"+string.Join("\n",model.Comments)+
            "\n\nParts and groups\n"+string.Join("\n",model.Parts.Select(p=>(p.Group+"/"+p.Name).TrimStart('/'))));
    }
    void ToggleClicked(object? s,RoutedEventArgs e)
    {
        Source.IsVisible=!Source.IsVisible;
        Toggle.Content=Source.IsVisible ? "3D view" : "Sculta code";
        Refresh();
    }
    void SetSelection(bool value)
    {
        if (model==null) return;
        foreach(var p in model.Parts) p.Include=value;
        Refresh(true); RefreshView();
    }
    void SelectAll(object? s,RoutedEventArgs e)=>SetSelection(true);
    void SelectNone(object? s,RoutedEventArgs e)=>SetSelection(false);
    void Fit(object? s,RoutedEventArgs e)=>Viewport.Reset();
    void ZoomIn(object? s,RoutedEventArgs e)=>Viewport.Zoom(1.2);
    void ZoomOut(object? s,RoutedEventArgs e)=>Viewport.Zoom(1/1.2);
    async void LoadExample(object? s,RoutedEventArgs e)=>await LoadFile(null);
    async void OpenClicked(object? s,RoutedEventArgs e)=>await Open();
}
