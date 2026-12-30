using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Controls.Primitives;

namespace RevSculta;

internal static class Dialogs
{
    public static Task Show(Window owner,string title,string message) => Display(owner,title,message,null);

    public static Task<bool> Confirm(Window owner,string title,string message,string accept)
        => Display(owner,title,message,accept);

    static Window Create(Window owner,string title,Control content,Control commands,double height)
    {
        var grid=new Grid { RowDefinitions=new RowDefinitions("*,Auto"),Margin=new Thickness(22) };
        Grid.SetRow(commands,1);
        grid.Children.Add(content);
        grid.Children.Add(commands);
        return new Window
        {
            Title=title, Width=Math.Min(owner.Width-40,720),Height=height,
            MinWidth=360,MinHeight=170,Content=grid,ShowInTaskbar=false,
            WindowStartupLocation=WindowStartupLocation.CenterOwner
        };
    }

    static async Task<bool> Display(Window owner,string title,string message,string? accept)
    {
        var text=new TextBox { Text=message, IsReadOnly=true,TextWrapping=TextWrapping.Wrap,Padding=new Thickness(14) };
        ScrollViewer.SetVerticalScrollBarVisibility(text,ScrollBarVisibility.Auto);
        var ok=new Button { Content=accept ?? "Close", IsDefault=true, Classes={"accent"} };
        var buttons=new StackPanel
        {
            Orientation=Orientation.Horizontal,Spacing=10,Margin=new Thickness(0,16,0,0),
            HorizontalAlignment=HorizontalAlignment.Right
        };
        var dialog=Create(owner,title,text,buttons,accept==null ? 430 : 230);
        if (accept!=null)
        {
            var cancel=new Button { Content="Cancel", IsCancel=true };
            cancel.Click+=(_,_)=>dialog.Close(false);
            buttons.Children.Add(cancel);
        }
        buttons.Children.Add(ok);
        ok.Click+=(_,_)=>dialog.Close(true);
        return await dialog.ShowDialog<bool>(owner);
    }

    public static async Task<string?> Rename(Window owner,string name)
    {
        var box=new TextBox { Text=name, MaxLength=96, VerticalAlignment=VerticalAlignment.Center };
        var cancel=new Button { Content="Cancel",IsCancel=true };
        var apply=new Button { Content="Apply", IsDefault=true, Classes={"accent"} };
        var buttons=new StackPanel { Orientation=Orientation.Horizontal,Spacing=10,
            HorizontalAlignment=HorizontalAlignment.Right,Children={cancel,apply} };
        var dialog=Create(owner,"Rename part",box,buttons,178);
        dialog.Opened+=(_,_)=> { box.Focus(); box.SelectAll(); };
        apply.Click+=(_,_)=>dialog.Close(box.Text?.Trim());
        cancel.Click+=(_,_)=>dialog.Close();
        return await dialog.ShowDialog<string?>(owner);
    }
}
