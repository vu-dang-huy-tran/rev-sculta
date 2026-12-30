using System.Globalization;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;

namespace RevSculta;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.GetCultureInfo("en-US");
        if (args is not ["--check-desktop",_] && CommandLine.Handles(args))
            return CommandLine.Run(args).GetAwaiter().GetResult();
        return AppBuilder.Configure<DesktopApp>().UsePlatformDetect().WithInterFont()
            .StartWithClassicDesktopLifetime(args);
    }
}

public sealed class DesktopApp : Application
{
    public override void Initialize()
    {
        RequestedThemeVariant=ThemeVariant.Light;
        Styles.Add(new FluentTheme());
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window=new Workspace();
            desktop.MainWindow=window;
            string? path=desktop.Args?.FirstOrDefault(s=>!s.StartsWith("-psn_",StringComparison.Ordinal));
            if (desktop.Args is ["--check-desktop",var target])
            {
                window.ShowActivated=false;
                window.ShowInTaskbar=false;
                window.Opened+=async (_,_)=> {
                    try { await DesktopCheck.Run(window,target); desktop.Shutdown(0); }
                    catch (Exception ex) { Console.Error.WriteLine(ex); desktop.Shutdown(1); }
                };
            }
            else window.Opened+=async (_,_)=> await window.LoadFile(path);
        }
        base.OnFrameworkInitializationCompleted();
    }
}
