using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace RevSculta;

public partial class Editor : Window
{
    readonly string file, folder;
    string saved="", disk="", details="";
    bool busy;

    public Editor(string scriptPath)
    {
        InitializeComponent();
        file=Path.GetFullPath(scriptPath);
        folder=Path.GetDirectoryName(file)!;
        if (new FileInfo(file).Length>16*1024*1024) throw new InvalidDataException("The script exceeds the 16 MB limit.");
        Title=Path.GetFileName(file)+"  ·  RevSculta";
        Location.Text=file;
        Location.ToolTip=file;
        disk=File.ReadAllText(file);
        Code.Text=disk;
        saved=Code.Text;
        Loaded+=async (_,_) => await Evaluate();
    }

    bool Save()
    {
        if (busy) return false;
        string tmp=Path.Combine(folder,Guid.NewGuid().ToString("N")+".tmp");
        try
        {
            if (File.Exists(file) && !string.Equals(File.ReadAllText(file),disk,StringComparison.Ordinal) &&
                MessageBox.Show(this,"This file changed outside RevSculta. Overwrite those changes?",
                "File conflict",MessageBoxButton.YesNo, MessageBoxImage.Warning)!=MessageBoxResult.Yes) return false;
            File.WriteAllText(tmp,Code.Text);
            File.Move(tmp,file,true);
            saved=disk=Code.Text;
            SetStatus("Script saved. Press F5 to refresh the preview.");
            return true;
        }
        catch (Exception ex) { App.Failure(ex); return false; }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }

    void SetStatus(string text,bool warning=false)
    {
        Status.Text=text;
        Status.ToolTip=text;
        Status.Foreground=warning ? Brushes.DarkRed : (Brush)FindResource("Ink");
    }

    internal async Task Evaluate(string? target=null)
    {
        if (busy) return;
        busy=true;
        Page.IsEnabled=false;
        Cursor=Cursors.Wait;
        string temporary=Path.Combine(Path.GetTempPath(),"revsculta-"+Guid.NewGuid().ToString("N")+".glb");
        try
        {
            SetStatus("Sculta is processing the scene…");
            var result=await Engine.Run(folder,Code.Text,target ?? temporary);
            details=result.Details;
            if (target==null)
            {
                var preview=await Task.Run(() => Model.Open(temporary));
                View.Show(preview);
            }
            SetStatus((target==null ? "" : Path.GetFileName(target)+" exported · ") + result.Summary,!result.Ok);
        }
        catch (Exception ex)
        {
            details=ex.Message;
            SetStatus("Preview unchanged. Open the validation report for error details.",true);
        }
        finally
        {
            busy=false;
            Page.IsEnabled=true;
            Cursor=null;
            try { File.Delete(temporary); } catch (IOException) { }
        }
    }

    void Changed(object sender,RoutedEventArgs e)
    {
        if (IsLoaded) SetStatus(Code.Text==saved ? "Press F5 to refresh the preview." : "Unsaved changes · Press F5 to preview or Ctrl+S to save.");
    }
    void SaveClicked(object s,RoutedEventArgs e) => Save();
    void CopyClicked(object s,RoutedEventArgs e)
    {
        try
        {
            var code=Code.Text;
            int cut=code.IndexOf("# --- MESH DATA |",StringComparison.Ordinal);
            if (cut<0) cut=code.IndexOf("# --- NETZDATEN |",StringComparison.Ordinal);
            bool abbreviated=cut>0 && code.Length>35000;
            if (abbreviated)
                code="# Excerpt from Modell.sculta. Edit only the top section. Leave the mesh data at the end of the file unchanged.\n"
                    +code[..cut];
            Clipboard.SetText(code);
            SetStatus(abbreviated ? "Copied code without large mesh arrays. Apply edits to the top section." :
                code.Contains("load(") ? "Code copied. The script also needs the meshes folder to run." : "Sculta code copied to the clipboard.");
        }
        catch (Exception ex) { App.Failure(ex); }
    }
    async void PreviewClicked(object s,RoutedEventArgs e) => await Evaluate();
    void ResetView(object s,RoutedEventArgs e) => View.Reset();
    void DetailsClicked(object s,RoutedEventArgs e) => App.TextWindow(this,"Sculta validation report",details);
    void FolderClicked(object s,RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo(folder) { UseShellExecute=true }); }
        catch (Exception ex) { App.Failure(ex); }
    }
    async void ExportClicked(object s,RoutedEventArgs e)
    {
        var dialog=new SaveFileDialog
        {
            Title="Export current code as a 3D model", InitialDirectory=folder,
            FileName=Path.GetFileNameWithoutExtension(file),
            Filter="glTF Binary|*.glb|STL|*.stl|Wavefront OBJ|*.obj|3D Manufacturing Format|*.3mf|STEP|*.step",
            AddExtension=true, OverwritePrompt=true
        };
        if (dialog.ShowDialog(this)!=true) return;
        var path=dialog.FileName;
        if (Path.GetExtension(path).ToLowerInvariant() is not (".glb" or ".stl" or ".obj" or ".3mf" or ".step"))
        { MessageBox.Show(this,"Use the .glb, .stl, .obj, .3mf, or .step file extension."); return; }
        if (Path.GetFullPath(path).StartsWith(Path.Combine(folder,"meshes")+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
        { MessageBox.Show(this,"The meshes folder is reserved for project geometry. Choose another location."); return; }
        await Evaluate(path);
    }

    void ConfirmClose(object? sender,CancelEventArgs e)
    {
        if (busy) { e.Cancel=true; return; }
        if (Code.Text==saved) return;
        var answer=MessageBox.Show(this,"Save changes to the Sculta file?","RevSculta",
            MessageBoxButton.YesNoCancel,MessageBoxImage.Question);
        e.Cancel=answer==MessageBoxResult.Cancel || (answer==MessageBoxResult.Yes && !Save());
    }

    async void KeyPressed(object s,KeyEventArgs e)
    {
        if (busy) return;
        if (Keyboard.Modifiers==ModifierKeys.Control && e.Key==Key.S) { e.Handled=true; Save(); }
        if (e.Key==Key.F5) { e.Handled=true; await Evaluate(); }
    }
}
