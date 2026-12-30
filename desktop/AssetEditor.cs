using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using static RevSculta.AssetCommands;

namespace RevSculta;

internal sealed class AssetEditor : Window
{
    readonly string file;
    readonly ComboBox sections = new() { ItemsSource=Sections.Select(s=>s.Name).ToArray(), SelectedIndex=0, HorizontalAlignment=HorizontalAlignment.Stretch };
    readonly ComboBox actions = new() { ItemsSource=Commands.Select(s=>s.Name).ToArray(), SelectedIndex=0, HorizontalAlignment=HorizontalAlignment.Stretch };
    readonly StackPanel form = new(), filters = new() { Orientation=Orientation.Horizontal };
    readonly TextBox details = CodeBox(true), batch = CodeBox(false);
    readonly TextBox index = new() { Width=56, MaxLength=9 }, channel = new() { Width=56, MaxLength=9 };
    readonly TextBox first = new() { Width=80, MaxLength=9, Text="0" };
    readonly TextBlock status = Caption(Status), hint = Caption("");
    readonly Button back = Make("Previous"), next = Make("Next"), extract = Make("Extract image…"), save = Make("Save GLB copy…",true);
    readonly List<TextBox> fields = [];
    string saved = Empty;
    bool busy, pending;
    int offset;
    Section Selection => Sections[sections.SelectedIndex];
    Command Operation => Commands[actions.SelectedIndex];

    public AssetEditor(string path)
    {
        file = path;
        Title = Path.GetFileName(path) + "  ·  RevSculta";
        Width=1090; Height=750; MinWidth=860; MinHeight=620;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        Foreground=Brush.Parse("#172134");
        Background=Brush.Parse("#F2F5FA");
        FontSize=14;
        batch.Text=Empty;
        var inspect=Make("Inspect",true);
        var add=Make("Add edit",true);
        var reset=Make("Clear list");
        var identity=new StackPanel
        {
            Children={Heading("GLB editor"),Caption(Intro)},
            VerticalAlignment=VerticalAlignment.Center
        };
        var header=Row(identity,save);
        var pager=Row(Line(Caption("Start ID"),first),Line(back,next));
        var queue=Row(Heading("Edit list"),Line(reset,add));
        var source=PanelCard(Heading("Source data"),Row(sections,inspect),filters,details,pager);
        var editor=PanelCard(Heading("New edit"),actions,hint,form,queue,batch);
        var panes=new Grid { ColumnDefinitions=new("*,*") };
        Grid.SetColumn(editor,1);
        source.Margin=new Thickness(0,0,8,0);
        editor.Margin=new Thickness(8,0,0,0);
        panes.Children.Add(source);
        panes.Children.Add(editor);
        var root=new DockPanel { Margin=new Thickness(18,14,18,14) };
        header.Margin=new Thickness(2,0,2,14);
        status.Margin=new Thickness(2,12,2,0);
        DockPanel.SetDock(header,Dock.Top);
        DockPanel.SetDock(status,Dock.Bottom);
        root.Children.Add(header);
        root.Children.Add(status);
        root.Children.Add(panes);
        Content=root;
        ConfigureSection();
        BuildForm();
        sections.SelectionChanged+=async (_,_)=>{ ConfigureSection(); await Inspect(0); };
        actions.SelectionChanged+=(_,_)=>BuildForm();
        inspect.Click+=async (_,_)=>await Inspect();
        back.Click+=async (_,_)=>await Inspect(Math.Max(0,offset-PageSize));
        next.Click+=async (_,_)=>await Inspect(offset+PageSize);
        add.Click+=(_,_)=>AddEdit();
        extract.Click+=async (_,_)=>await Write(true);
        save.Click+=async (_,_)=>await Write(false);
        reset.Click+=async (_,_)=>{ if (batch.Text!=Empty && await Confirm("Clear all queued edits?")) batch.Text=Empty; };
        Opened+=async (_,_)=>{ if (Owner is Window owner) Icon=owner.Icon; await Inspect(0); };
        bool confirmed=false, prompting=false;
        Closing+=async (_,e)=>
        {
            if (confirmed) return;
            if (busy || prompting) { e.Cancel=true; return; }
            if (!pending && (batch.Text==Empty || batch.Text==saved)) return;
            e.Cancel=true;
            prompting=true;
            try { if (await Confirm("Discard unsaved edits?")) { confirmed=true; Close(); } }
            finally { prompting=false; }
        };
    }

    static TextBlock Caption(string text)=>new()
    {
        Text=text, FontSize=13, TextWrapping=TextWrapping.Wrap, VerticalAlignment=VerticalAlignment.Center,
        Foreground=Brush.Parse("#556884")
    };

    static TextBlock Heading(string text)=>new() { Text=text, FontSize=17, FontWeight=FontWeight.SemiBold, VerticalAlignment=VerticalAlignment.Center };

    static Button Make(string text,bool primary=false)
    {
        var b=new Button
        {
            Content=text, Height=35, Padding=new Thickness(12,0,12,0), FontSize=13,
            VerticalContentAlignment=VerticalAlignment.Center, FontWeight=FontWeight.SemiBold
        };
        b.CornerRadius=new CornerRadius(7);
        b.BorderBrush=Brush.Parse(primary ? "#3658E8":"#DAE2EE");
        b.BorderThickness=new Thickness(1);
        b.Background=primary ? b.BorderBrush : Brushes.White;
        b.Foreground=primary ? Brushes.White : Brush.Parse("#19253A");
        if (primary) b.Classes.Add("accent");
        return b;
    }

    static TextBox CodeBox(bool readOnly)
    {
        var box=new TextBox
        {
            IsReadOnly=readOnly, AcceptsReturn=true, FontSize=13, Padding=new Thickness(12),
            FontFamily=new FontFamily("Menlo,DejaVu Sans Mono,Cascadia Mono,Consolas"),
            VerticalContentAlignment=VerticalAlignment.Top, TextWrapping=TextWrapping.Wrap,
            Background=Brush.Parse("#F6F9FF"),
            Foreground=Brush.Parse("#203B67")
        };
        ScrollViewer.SetVerticalScrollBarVisibility(box,ScrollBarVisibility.Auto);
        return box;
    }

    static StackPanel Line(params Control[] controls)
    {
        var line=new StackPanel { Orientation=Orientation.Horizontal };
        foreach (var c in controls)
        {
            if (line.Children.Count>0) c.Margin=new Thickness(8,0,0,0);
            line.Children.Add(c);
        }
        return line;
    }

    static DockPanel Row(Control left,Control right)
    {
        var row=new DockPanel();
        right.Margin=new Thickness(9,0,0,0);
        DockPanel.SetDock(right,Dock.Right);
        row.Children.Add(right);
        row.Children.Add(left);
        return row;
    }

    static Border PanelCard(params Control[] rows)
    {
        var layout=new Grid();
        for (int i=0;i<rows.Length;i++)
        {
            var c=rows[i];
            layout.RowDefinitions.Add(new RowDefinition { Height=c is TextBox ? new GridLength(1,GridUnitType.Star) : GridLength.Auto });
            if (i!=0) c.Margin=new Thickness(0,9,0,0);
            Grid.SetRow(c,i);
            layout.Children.Add(c);
        }
        return new Border
        {
            Child=layout, Background=Brushes.White, Padding=new Thickness(16), CornerRadius=new CornerRadius(12),
            BorderThickness=new Thickness(1), BorderBrush=Brush.Parse("#DAE2EE")
        };
    }

    void ConfigureSection()
    {
        filters.Children.Clear();
        var section=Selection;
        first.Text="0";
        first.IsEnabled=section.Key!="summary";
        index.Text=section.Channel!=null ? "0":"";
        channel.Text="0";
        if (section.Index!=null)
        {
            filters.Children.Add(Caption(section.Index));
            index.Margin=new Thickness(7,0,10,0);
            filters.Children.Add(index);
        }
        if (section.Channel!=null)
        {
            filters.Children.Add(Caption(section.Channel));
            channel.Margin=new Thickness(7,0,0,0);
            filters.Children.Add(channel);
        }
        else if (section.Key=="images") filters.Children.Add(extract);
        else if (section.Index!=null) filters.Children.Add(Caption("Leave blank to list all."));
        else filters.Children.Add(Caption("Use source IDs from this panel for edits."));
    }

    void BuildForm()
    {
        var cmd=Operation;
        hint.Text=cmd.Hint;
        fields.Clear();
        form.Children.Clear();
        pending=false;
        foreach (var f in cmd.Fields)
        {
            var input=new TextBox { Text=f.Value, Height=34, VerticalContentAlignment=VerticalAlignment.Center };
            fields.Add(input);
            input.TextChanging+=(_,_)=>pending=true;
            var row=new DockPanel { Margin=new Thickness(0,0,0,4) };
            var label=Caption(f.Name);
            label.Width=113;
            DockPanel.SetDock(label,Dock.Left);
            row.Children.Add(label);
            if (f.Key=="path")
            {
                var choose=Make("Browse…");
                choose.Margin=new Thickness(7,0,0,0);
                choose.Click+=async (_,_)=>{
                    try { if (await ChooseImage() is string image) input.Text=image; }
                    catch (Exception ex) { Report(ex.Message,true); }
                };
                DockPanel.SetDock(choose,Dock.Right);
                row.Children.Add(choose);
            }
            row.Children.Add(input);
            form.Children.Add(row);
        }
    }

    void Report(string message,bool error=false)
    {
        status.Text=message;
        status.Foreground=error ? Brushes.Firebrick : Caption("").Foreground;
    }

    void Busy(bool value)
    {
        busy=value;
        ((DockPanel)Content!).IsEnabled=!value;
    }

    async Task Inspect(int? requested=null)
    {
        if (busy) return;
        Busy(true);
        try
        {
            int start=requested ?? Number(first.Text,"Start ID",0);
            if (!string.IsNullOrWhiteSpace(index.Text) && (Selection.Key is "images" or "textures" or "nodes" or "materials"))
                start=0;
            details.Text="Reading source…";
            details.Text=await Read(file,Selection,index.Text,channel.Text,start);
            offset=start;
            first.Text=start.ToString();
            back.IsEnabled=start>0;
            next.IsEnabled=CanPage(Selection,index.Text,details.Text,start);
            Report(Status);
        }
        catch (Exception ex)
        {
            details.Text=ex.Message;
            Report("Check the IDs or select another section.",true);
        }
        finally { Busy(false); }
    }

    void AddEdit()
    {
        try
        {
            batch.Text=Append(batch.Text,Operation,fields.Select(f=>f.Text).ToArray());
            batch.CaretIndex=batch.Text.Length;
            pending=false;
            Report("Edit added. Add another or save the list as a new GLB.");
        }
        catch (Exception ex) { Report(ex.Message,true); }
    }

    async Task Write(bool image)
    {
        if (busy) return;
        try
        {
            if (!image && pending) { Report("Add the current form to the edit list first.",true); return; }
            if (!image && (string.IsNullOrWhiteSpace(batch.Text) || batch.Text==Empty))
            { Report("Add an edit to the list before saving.",true); return; }
            int id=image ? Number(index.Text,"Image ID") : -1;
            if (await Destination(image,id) is not string path) return;
            if (!Path.HasExtension(path)) path+=image ? ".png":".glb";
            if (File.Exists(path)) throw new IOException("This file already exists. Choose a new name.");
            Busy(true);
            Report(image ? "Extracting image…":"Writing GLB…");
            string message=image ? await Task.Run(()=>GltfAsset.Extract(file,id,path)) : await Save(file,batch.Text,path);
            if (!image) saved=batch.Text!;
            Report(message.Split('\n',2)[0]);
        }
        catch (Exception ex) { Report(ex.Message,true); }
        finally { Busy(false); }
    }

    Task<bool> Confirm(string text)=>Dialogs.Confirm(this,"GLB editor",text,"Discard");

    async Task<string?> ChooseImage()
    {
        var files=await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title="Choose a texture",
            FileTypeFilter=[new FilePickerFileType("PNG or JPEG") { Patterns=["*.png","*.jpg","*.jpeg"] }]
        });
        return files.FirstOrDefault()?.TryGetLocalPath();
    }

    async Task<string?> Destination(bool image,int id)
    {
        using var selection=await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title=image ? "Extract the original image" : "Save a new GLB",
            SuggestedFileName=Path.GetFileNameWithoutExtension(file)+(image ? $"-image-{id}" : "-edited.glb"),
            DefaultExtension=image ? null:"glb", ShowOverwritePrompt=false,
            FileTypeChoices=image ?
                [new FilePickerFileType("PNG or JPEG") { Patterns=["*.png","*.jpg","*.jpeg"] }] :
                [new FilePickerFileType("GLB scene") { Patterns=["*.glb"] }]
        });
        if (selection==null) return null;
        return selection.TryGetLocalPath() ?? throw new IOException("Choose a local file.");
    }
}
