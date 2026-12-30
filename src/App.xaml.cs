using System.Globalization;
using System.Windows;
using System.Windows.Controls;

namespace RevSculta;

public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        CultureInfo.DefaultThreadCurrentCulture=CultureInfo.GetCultureInfo("en-US");
        if (CommandLine.Handles(e.Args))
        {
            ShutdownMode=ShutdownMode.OnExplicitShutdown;
            Shutdown(await CommandLine.Run(e.Args));
            return;
        }

        var window = new MainWindow();
        window.Show();
        var input=e.Args.FirstOrDefault();
        if (input?.EndsWith(".sculta",StringComparison.OrdinalIgnoreCase)==true)
            await window.LoadFile(null);
        await window.LoadFile(input);
    }

    internal static void Failure(Exception ex)
    {
        string msg=ex.Message;
        MessageBox.Show(msg[..Math.Min(msg.Length,1700)],"RevSculta",MessageBoxButton.OK,MessageBoxImage.Warning);
    }

    internal static void TextWindow(Window owner,string title,string text)
    {
        var box=new TextBox
        {
            Text=text, IsReadOnly=true, TextWrapping=TextWrapping.Wrap,
            FontFamily=new System.Windows.Media.FontFamily("Consolas"),
            Padding=new Thickness(16), VerticalContentAlignment=VerticalAlignment.Top,
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto
        };
        new Window
        {
            Owner=owner, WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Width=Math.Min(owner.ActualWidth-40,760), Height=Math.Min(owner.ActualHeight-40,550),
            Title=title, Content=box
        }.ShowDialog();
    }
}
