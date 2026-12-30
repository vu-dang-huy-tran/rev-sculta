using System.Globalization;

namespace RevSculta;

// Both desktop hosts use the same commands. The Unix host enters here before starting
// Avalonia, so stdio and batch conversion work over SSH with no display server.
internal static class CommandLine
{
    const string Help = """
        RevSculta
          RevSculta [file]
          RevSculta --setup FOLDER
          RevSculta --mcp [--root FOLDER]
          RevSculta --convert INPUT OUTPUT_FOLDER [--split] [--mesh-only] [--external]
                      [--ground] [--y-up] [--unit=mm|cm|m|in] [--scale=1]
        """;

    public static bool Handles(string[] args) => args.Length>0 && args[0].StartsWith("--", StringComparison.Ordinal);

    public static async Task<int> Run(string[] args)
    {
        try
        {
            // A Windows GUI host may have redirected streams but no attached console.
            Console.SetOut(new StreamWriter(Console.OpenStandardOutput(),new System.Text.UTF8Encoding(false)) { AutoFlush=true });
            switch (args)
            {
                case ["--help"]:
                    Console.WriteLine(Help);
                    return 0;
                case ["--setup", var folder]:
                    Console.WriteLine(AgentSetup.Configure(folder));
                    return 0;
                case ["--mcp"]:
                case ["--mcp","--root",_]:
                    await new McpServer(args.Length==3 ? args[2] : Environment.CurrentDirectory).Run();
                    return 0;
                case ["--convert",var path,var destination,..]:
                    var options = new Settings();
                    foreach (var flag in args.Skip(3))
                    {
                        options=flag switch
                        {
                            "--split" => options,
                            "--mesh-only" => options with { Recognize=false },
                            "--external" => options with { Embed=false },
                            "--ground" => options with { Ground=true },
                            "--y-up" => options with { YUp=true },
                            "--unit=mm" or "--unit=cm" or "--unit=m" or "--unit=in" => options with { Unit=flag[7..] },
                            _ when flag.StartsWith("--scale=",StringComparison.Ordinal)
                                && double.TryParse(flag[8..].Replace(',','.'),NumberStyles.Float,CultureInfo.InvariantCulture,out double scale)
                                && scale is >= 1e-6 and <= 1e6 => options with { Scale=scale },
                            _ => throw new ArgumentException("Invalid option " + flag)
                        };
                    }
                    var source=Model.Open(path);
                    if (args.Skip(3).Contains("--split")) source=source.Split();
                    Console.WriteLine(await Project.Create(source,options,destination));
                    return 0;
                default:
                    Console.Error.WriteLine(Help);
                    return 2;
            }
        }
        catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
    }
}
