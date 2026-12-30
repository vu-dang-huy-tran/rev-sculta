using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace RevSculta;

public partial class MainWindow : Window
{
    Model? model, original;
    bool busy, loading;
    static string Demo => Path.Combine(AppContext.BaseDirectory, "examples", "Camera.glb");

    public MainWindow()
    {
        InitializeComponent();
        CreateButton.IsEnabled=false;
        MaxHeight=SystemParameters.WorkArea.Height;
        MaxWidth=SystemParameters.WorkArea.Width;
    }

    internal async Task LoadFile(string? path)
    {
        if (busy) return;
        if (path?.EndsWith(".sculta", StringComparison.OrdinalIgnoreCase) == true)
        {
            try { new Editor(Path.GetFullPath(path)) { Owner=this }.ShowDialog(); }
            catch (Exception ex) { App.Failure(ex); }
            return;
        }
        Busy("Loading model…");
        try
        {
            var imported=await Task.Run(() => Model.Open(path ?? Demo));
            original=imported;
            AssetButton.IsEnabled=imported.IsGltf;
            loading=true;
            Split.IsChecked=false;
            Ground.IsChecked=false;
            ScaleInput.Text="1";
            Axis.SelectedIndex=imported.IsGltf ? 1 : 0;
            Axis.IsEnabled=!imported.IsGltf;
            Units.ToolTip=imported.IsGltf ? "RevSculta converts glTF coordinates from meters to the selected unit." :
                "The unit used by the source file. A coordinate of 1 represents one selected unit.";
            SampleTag.Visibility=path==null ? Visibility.Visible : Visibility.Collapsed;
            SourceText.Visibility=Visibility.Collapsed;
            ModeText.Text="Sculta code";
            FileTitle.Text=Path.GetFileName(imported.Source);
            FileTitle.ToolTip=imported.Source;
            loading=false;
            Display(imported);
        }
        catch (Exception ex) { App.Failure(ex); }
        finally { loading=false; Ready(); }
    }

    void Display(Model m)
    {
        model=m;
        View.Show(m, Axis.SelectedIndex==1);
        BindParts();
    }

    void BindParts()
    {
        var embedded=model==null ? [] : Project.Embedded(model,Options() ?? new Settings());
        PartList.ItemsSource=model?.Parts.Select(p => new
        {
            Part=p, Kind=Parametric.IsChecked == true && p.Shape!=null ? p.Shape.Label : embedded.Contains(p) ? "Facets" : "OBJ",
            Tint=new SolidColorBrush(OrbitView.Tint(p)),
            Tip=(string.IsNullOrEmpty(p.Group) ? "" : p.Group+" / ")+p.Name + $" · Triangles {p.Indices.Count/3:N0}\nRight-click to rename"
        }).ToList();
        UpdateStats();
    }

    void Busy(string message)
    {
        busy=true;
        Page.IsEnabled=false;
        Status.Text=message;
        Cursor=Cursors.Wait;
    }

    void Ready()
    {
        busy=false;
        Page.IsEnabled=true;
        Cursor=null;
        UpdateStats();
    }

    Settings? Options()
    {
        if (!double.TryParse(ScaleInput.Text.Trim().Replace(',','.'),NumberStyles.Float,CultureInfo.InvariantCulture,
                out double scale) || !(scale is >= 1e-6 and <= 1e6)) return null;
        var item=(ComboBoxItem)Units.SelectedItem;
        return new Settings((string)item.Tag, Axis.SelectedIndex==1,scale,Ground.IsChecked==true,Parametric.IsChecked==true,Embed.IsChecked==true);
    }

    void UpdateStats()
    {
        if (!IsInitialized || loading || busy) return;
        if (model==null) { Status.Text="Drop a 3D file here or click Open file."; return; }
        var selected=model.Parts.Where(p => p.Include).ToArray();
        int n=selected.Length;
        PartCount.Text=$"Parts  {n}/{model.Parts.Count}";
        var cfg=Options();
        CreateButton.IsEnabled=n>0 && cfg!=null;
        ScaleInput.BorderBrush=cfg==null ? Brushes.Crimson : (Brush)FindResource("Edge");
        int shapes=selected.Count(p => p.Shape!=null && Parametric.IsChecked==true);
        int embedded=cfg==null ? 0 : Project.Embedded(model,cfg).Count;
        Summary.Text=$"Shapes {shapes}  ·  Embedded {embedded}  ·  OBJ {n-shapes-embedded}";
        Statistics.Text=$"Vertices {selected.Sum(p=>p.Vertices.Count):N0}   ·   Triangles {selected.Sum(p=>p.Indices.Count/3):N0}";
        Dimensions.Text="No parts selected";
        if (n>0 && cfg!=null)
        {
            var (min,max)=model.Bounds();
            var size=max-min;
            if (!model.IsGltf && cfg.YUp) (size.Y,size.Z)=(size.Z,size.Y);
            string Format(float v) => (v*cfg.Scale*cfg.Factor(model)).ToString("G6",CultureInfo.CurrentCulture);
            Dimensions.Text=$"{Format(size.X)} × {Format(size.Y)} × {Format(size.Z)} {cfg.Unit}    ·    X × Y × Z";
        }
        string? note=cfg==null ? "Enter a scale factor between 0.000001 and 1000000." :
            n==0 ? "Select at least one part." :
            View.Reduced ? "Simplified preview. The export includes all triangles." :
            model.Warnings.Count>0 ? $"Import warnings ({model.Warnings.Count}). See File info for details." : null;
        Status.Text=note ?? (SampleTag.IsVisible ? "Drop your model here or click Open file." :
            "Ready to create a Sculta project.");
        StateDot.Fill=note!=null ? Brushes.DarkOrange : new SolidColorBrush(Color.FromRgb(10,159,117));
        if (SourceText.Visibility==Visibility.Visible)
            SourceText.Text=n>0 && cfg!=null ? Project.Script(model,cfg,preview:true) : Status.Text;
    }

    async void OpenClicked(object sender,RoutedEventArgs e)
    {
        if (busy) return;
        var dialog=new OpenFileDialog
        {
            Title="Open a 3D file or Sculta project",
            Filter="All supported files|*.glb;*.gltf;*.mesh;*.mesh.xml;*.obj;*.stl;*.ply;*.off;*.sculta|3D models|*.glb;*.gltf;*.mesh;*.mesh.xml;*.obj;*.stl;*.ply;*.off|Sculta projects|*.sculta"
        };
        if (dialog.ShowDialog(this)==true) await LoadFile(dialog.FileName);
    }

    void EditAsset(object sender,RoutedEventArgs e)
    {
        if (busy || original?.IsGltf!=true) return;
        try { new AssetEditor(original.Source) { Owner=this }.ShowDialog(); }
        catch (Exception ex) { App.Failure(ex); }
    }

    async void CreateClicked(object sender, RoutedEventArgs e)
    {
        if (busy || model==null || !CreateButton.IsEnabled || Options() is not Settings cfg) return;
        var dialog = new OpenFolderDialog { Title="Choose where to create the new project folder" };
        if (dialog.ShowDialog(this)!=true) return;
        string saved;
        Busy("Creating the project and validating it with Sculta…");
        try { saved=await Task.Run(() => Project.Create(model,cfg,dialog.FolderName)); }
        catch (Exception ex) { App.Failure(ex); return; }
        finally { Ready(); }
        Status.Text="Created "+saved;
        Status.ToolTip=saved;
        if (IsLoaded) await LoadFile(saved);
    }

    async void ChangeSplit(object sender,RoutedEventArgs e)
    {
        if (original==null || busy) return;
        Busy("Finding connected faces…");
        try
        {
            if (Split.IsChecked==true) Display(await Task.Run(original.Split));
            else Display(original);
        }
        catch (Exception ex) { Split.IsChecked=false; Display(original); App.Failure(ex); }
        finally { Ready(); }
        if (Split.IsChecked==true && model?.Parts.Count==original.Parts.Count)
            Status.Text="No additional loose parts found in the existing groups.";
    }

    void InfoClicked(object sender,RoutedEventArgs e)
    {
        if (model==null) return;
        string text=model.Source + "\n\n" + string.Join("\n",model.Warnings.Distinct())+
            $"\n\nComments ({model.Comments.Count})\n"+string.Join("\n",model.Comments)+
            "\n\nParts and groups\n"+string.Join("\n",model.Parts.Select(p => (p.Group+"/"+p.Name).TrimStart('/')));
        App.TextWindow(this,"File info",text);
    }

    void SetupClicked(object sender,RoutedEventArgs e)
    {
        var dialog=new OpenFolderDialog
        {
            Title="Choose a project folder for Codex and Claude Code · Create .codex/config.toml and .mcp.json",
            InitialDirectory=model!=null && SampleTag.Visibility!=Visibility.Visible ?
                Path.GetDirectoryName(model.Source)! : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
        };
        if (dialog.ShowDialog(this)!=true) return;
        try { App.TextWindow(this,"RevSculta MCP server setup",AgentSetup.Configure(dialog.FolderName)); }
        catch (Exception ex) { App.Failure(ex); }
    }

    void ShowSource(object sender,RoutedEventArgs e)
    {
        bool show=SourceText.Visibility!=Visibility.Visible;
        SourceText.Visibility=show ? Visibility.Visible : Visibility.Collapsed;
        ModeText.Text=show ? "3D view" : "Sculta code";
        UpdateStats();
    }
    void SelectParts(bool active)
    {
        if (model==null) return;
        foreach (var p in model.Parts) p.Include=active;
        BindParts();
        View.Refresh(Axis.SelectedIndex==1);
    }
    void PartChanged(object sender, RoutedEventArgs e)
    {
        if (loading || !IsInitialized) return;
        View.Refresh(Axis.SelectedIndex==1);
        UpdateStats();
    }
    void AxisChanged(object s,RoutedEventArgs e) => PartChanged(s,e);
    void OptionChanged(object s,RoutedEventArgs e) => UpdateStats();
    void ParamChanged(object s,RoutedEventArgs e)
    {
        if (IsInitialized && !loading) BindParts();
    }

    void RenamePart(object sender, MouseButtonEventArgs e)
    {
        if (model==null || sender is not CheckBox row) return;
        int i=PartList.Items.IndexOf(row.DataContext);
        if (i<0) return;
        e.Handled=true;
        var part=model.Parts[i];
        var input=new TextBox { Text=part.Name, MaxLength=96, Height=37, Margin=new Thickness(0,0,0,15) };
        var enter=new Button { IsDefault=true, Content="Apply", HorizontalAlignment=HorizontalAlignment.Right,
            Style=(Style)FindResource("Primary") };
        var panel=new StackPanel { Margin=new Thickness(18) };
        panel.Children.Add(input);
        panel.Children.Add(enter);
        var dialog=new Window { Owner=this,WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Title="Rename part in Sculta code", Width=390, SizeToContent=SizeToContent.Height,
            ResizeMode=ResizeMode.NoResize, Content=panel };
        dialog.Loaded+=(_,_)=>{ input.Focus(); input.SelectAll(); };
        dialog.PreviewKeyDown+=(_,key)=>{ if (key.Key==Key.Escape) dialog.Close(); };
        enter.Click+=(_,_)=>dialog.DialogResult=true;
        if (dialog.ShowDialog()==true && !string.IsNullOrWhiteSpace(input.Text))
        {
            part.Name=new string(input.Text.Where(c=>!char.IsControl(c) && c!='\u2028' && c!='\u2029').ToArray()).Trim();
            BindParts();
            PartList.ScrollIntoView(PartList.Items[i]);
        }
    }
    void SelectAll(object s,RoutedEventArgs e) => SelectParts(true);
    void SelectNone(object s,RoutedEventArgs e) => SelectParts(false);
    void ZoomIn(object s,RoutedEventArgs e) => View.Zoom(1.2);
    void ZoomOut(object s,RoutedEventArgs e) => View.Zoom(1/1.2);
    void ResetView(object s,RoutedEventArgs e) => View.Reset();
    async void SampleClicked(object s,RoutedEventArgs e) => await LoadFile(null);
    async void HandleDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length>0)
        {
            if (files.Length>1) MessageBox.Show(this,"Open one file at a time.");
            else await LoadFile(files[0]);
        }
    }
    void KeyPressed(object sender, KeyEventArgs e)
    {
        if (busy) return;
        if (Keyboard.Modifiers==ModifierKeys.Control && e.Key==Key.O) OpenClicked(sender,e);
        else if (Keyboard.Modifiers==ModifierKeys.Control && e.Key==Key.S) CreateClicked(sender,e);
        else if (e.Key==Key.F && !ScaleInput.IsKeyboardFocused) View.Reset();
    }
}
