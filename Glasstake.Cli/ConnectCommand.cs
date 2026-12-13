using System.IO;
using Glasstake.Core.Connect;

namespace Glasstake.Cli;

/// <summary>
/// glasstake connect: registers the Glasstake MCP server with Claude Code and Claude Desktop (I1's ClaudeConnect;
/// other servers are kept, each changed file is backed up first). The same as Studio's "Connect to Claude".
/// </summary>
internal static class ConnectCommand
{
    public const string Usage = """
        glasstake connect [--server <Glasstake.Mcp.exe>]

        Adds the "glasstake" MCP server to every installed Claude app for this user (Claude Code, Claude Desktop, the
        Store build of Claude Desktop). Other servers stay; a changed file is backed up first. Afterwards restart
        Claude Desktop, and run /mcp in Claude Code.

        Options:
          --server <exe>   The MCP server to register (default: Glasstake.Mcp.exe next to glasstake.exe).

        Exit codes: 0 connected (or already connected), 1 a file could not be written or no server was found.
        """;

    public static int Run(string[] args, ClaudeHome? home = null)
    {
        if (args.Any(a => a is "-h" or "--help"))
        {
            Console.WriteLine(Usage);
            return Program.Ok;
        }

        string? server = null;

        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--server" && i + 1 < args.Length)
                server = args[++i];
            else
            {
                Console.Error.WriteLine($"glasstake connect: unknown option '{args[i]}'.");
                return Program.Error;
            }
        }

        server = Path.GetFullPath(server ?? ClaudeConnect.InstalledServer);

        if (!File.Exists(server))
        {
            Console.Error.WriteLine($"glasstake connect: there is no MCP server at '{server}'. Pass --server <path to Glasstake.Mcp.exe>.");
            return Program.Error;
        }

        var results = ClaudeConnect.Connect(server, home);

        foreach (var result in results)
            Console.WriteLine($"{result.Client}: {Describe(result)}");

        if (results.All(a => a.Status == ConnectStatus.NotInstalled))
            Console.WriteLine("No Claude app is installed for this user: nothing was written.");
        else if (results.Any(a => a.Changed))
            Console.WriteLine("Restart Claude Desktop, and run /mcp in Claude Code.");

        return results.Any(a => a.Status == ConnectStatus.Failed) ? Program.Error : Program.Ok;
    }

    private static string Describe(ConnectResult result) => result.Status switch
    {
        ConnectStatus.Added => $"connected ({result.Path}{(result.Backup == null ? "" : $", backup {result.Backup}")})",
        ConnectStatus.Updated => $"updated from {result.PreviousCommand} ({result.Path}{(result.Backup == null ? "" : $", backup {result.Backup}")})",
        ConnectStatus.Unchanged => "already connected",
        ConnectStatus.NotInstalled => "not installed",
        _ => $"failed: {result.Error} ({result.Path})"
    };
}
