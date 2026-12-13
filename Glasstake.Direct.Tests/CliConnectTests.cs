using System.IO;
using Glasstake.Cli;
using Glasstake.Core.Connect;
using Xunit;

namespace Glasstake.Direct.Tests;

/// <summary>
/// glasstake connect: a thin wrapper over I1's ClaudeConnect, tried on a made-up user profile (no real Claude config).
/// </summary>
public class CliConnectTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "glasstake-connect-" + Guid.NewGuid().ToString("N")[..10]);

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, true);
    }

    [Fact]
    public void Connect_registers_the_server_with_an_installed_claude_code_and_keeps_other_servers()
    {
        var profile = Path.Combine(_root, "profile");
        Directory.CreateDirectory(Path.Combine(profile, ".claude"));
        File.WriteAllText(Path.Combine(profile, ".claude.json"), """{ "mcpServers": { "other": { "command": "other.exe" } } }""");
        var server = Path.Combine(_root, "Glasstake.Mcp.exe");
        File.WriteAllText(server, "");
        var home = new ClaudeHome(profile, Path.Combine(_root, "appdata"), Path.Combine(_root, "local"));

        Assert.Equal(Program.Ok, ConnectCommand.Run(["--server", server], home));
        var config = File.ReadAllText(Path.Combine(profile, ".claude.json"));
        Assert.Contains("glasstake", config);
        Assert.Contains("other.exe", config);

        //Again: unchanged.
        Assert.Equal(Program.Ok, ConnectCommand.Run(["--server", server], home));

        Assert.Equal(Program.Ok, ConnectCommand.Run(["--help"], home));
        Assert.Equal(Program.Error, ConnectCommand.Run(["--server", Path.Combine(_root, "missing.exe")], home));
        Assert.Equal(Program.Error, ConnectCommand.Run(["--bogus"], home));
    }
}
