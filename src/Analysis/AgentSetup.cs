using System.Text;
using System.Text.Json;

namespace RevSculta;

internal static class AgentSetup
{
    public static string Configure(string directory)
    {
        string folder=Path.GetFullPath(directory);
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException(folder);
        var executable = OperatingSystem.IsWindows() ? "RevSculta.exe" : "RevSculta";
        string command=Environment.ProcessPath ?? "";
        if (!Path.GetFileName(command).Equals(executable,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Run setup directly from {executable}.");
        if (OperatingSystem.IsMacOS() && command.Contains("/AppTranslocation/",StringComparison.Ordinal))
            throw new InvalidOperationException("Move RevSculta.app to Applications in Finder and relaunch it before setting up the agent.");
        var args=new[]{"--mcp","--root",folder};
        var json=JsonSerializer.Serialize(new{mcpServers=new{revsculta=new{type="stdio",command,args}}},
            new JsonSerializerOptions{WriteIndented=true});
        var toml="[mcp_servers.revsculta]\ncommand = "+JsonSerializer.Serialize(command)+
            "\nargs = "+JsonSerializer.Serialize(args)+"\nstartup_timeout_sec = 45\ntool_timeout_sec = 240\n";
        var report=new StringBuilder();
        void Write(string relative,string data)
        {
            string path=Path.Combine(folder,relative);
            if (File.Exists(path))
            {
                if (File.ReadAllText(path).Trim()==data.Trim()) report.AppendLine(relative+" is already configured.");
                else report.AppendLine(relative+" already exists. RevSculta left it unchanged. Add the following entry if needed.\n"+data);
                return;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var output=new StreamWriter(new FileStream(path,FileMode.CreateNew,FileAccess.Write));
            output.WriteLine(data);
            report.AppendLine(relative+" created.");
        }
        Write(".mcp.json",json);
        Write(".codex/config.toml",toml);
        report.AppendLine("\nOpen the project in Codex or Claude Code. If prompted, approve the revsculta MCP server.");
        report.AppendLine("Place your model in this folder or a subfolder. Keep the RevSculta program files in their current location.");
        report.AppendLine("\nExample prompt\nUse RevSculta to open Camera-Unnamed.glb and widen both the flash and its diffuser by 20%. Validate the model and save it as Camera_V2.");
        return report.ToString();
    }
}
