using System.IO;
using System.Text.Json.Nodes;
using Glasstake.Core.Connect;
using Xunit;

namespace Glasstake.Mcp.Tests;

/// <summary>
/// "Connect to Claude": the glasstake entry in Claude Code's and Claude Desktop's configuration files. Runs on fake
/// profile folders only, never on the user's real configuration.
/// </summary>
public sealed class ClaudeConnectTests : IDisposable
{
    private const string Server = @"C:\Users\Test\AppData\Local\Programs\Glasstake\Glasstake.Mcp.exe";
    private static readonly DateTime Now = new(2026, 12, 13, 10, 30, 0);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "Glasstake.Mcp.Tests", "Connect-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly ClaudeHome _home;

    public ClaudeConnectTests()
    {
        _home = new ClaudeHome(Path.Combine(_root, "profile"), Path.Combine(_root, "roaming"), Path.Combine(_root, "local"));
        Directory.CreateDirectory(_home.UserProfile);
        Directory.CreateDirectory(_home.AppData);
        Directory.CreateDirectory(_home.LocalAppData);
    }

    public void Dispose() => Directory.Delete(_root, true);

    private string CodeFile => Path.Combine(_home.UserProfile, ".claude.json");
    private string DesktopFile => Path.Combine(_home.AppData, "Claude", "claude_desktop_config.json");

    private string StoreFile(string package = "Claude_pzs8sxrjxfjjc") =>
        Path.Combine(_home.LocalAppData, "Packages", package, "LocalCache", "Roaming", "Claude", "claude_desktop_config.json");

    private static JsonObject Load(string path) => (JsonObject)JsonNode.Parse(File.ReadAllText(path))!;

    private string[] Backups(string path) => Directory.GetFiles(Path.GetDirectoryName(path)!, Path.GetFileName(path) + ".glasstake-backup-*");

    [Fact]
    public void Nothing_is_written_when_no_Claude_app_is_installed()
    {
        var results = ClaudeConnect.Connect(Server, _home, Now);

        Assert.All(results, r => Assert.Equal(ConnectStatus.NotInstalled, r.Status));
        Assert.Contains(results, r => r.Client == ClaudeClient.ClaudeCode);
        Assert.Contains(results, r => r.Client == ClaudeClient.ClaudeDesktop);
        Assert.Contains(results, r => r.Client == ClaudeClient.ClaudeDesktopStore);
        Assert.False(File.Exists(CodeFile));
        Assert.False(Directory.Exists(Path.Combine(_home.AppData, "Claude")));
    }

    [Fact]
    public void Claude_Code_keeps_its_other_servers_and_settings()
    {
        File.WriteAllText(CodeFile, """
            {
              "numStartups": 42,
              "theme": "dark",
              "projects": { "C:/work": { "allowedTools": ["Bash"] } },
              "mcpServers": {
                "github": { "type": "stdio", "command": "gh-mcp.exe", "args": ["--read-only"], "env": { "TOKEN": "x" } }
              }
            }
            """);

        var result = ClaudeConnect.Connect(Server, _home, Now).Single(r => r.Client == ClaudeClient.ClaudeCode);

        Assert.Equal(ConnectStatus.Added, result.Status);
        var json = Load(CodeFile);
        Assert.Equal(42, json["numStartups"]!.GetValue<int>());
        Assert.Equal("dark", json["theme"]!.GetValue<string>());
        Assert.Equal("Bash", json["projects"]!["C:/work"]!["allowedTools"]![0]!.GetValue<string>());

        var github = json["mcpServers"]!["github"]!;
        Assert.Equal("gh-mcp.exe", github["command"]!.GetValue<string>());
        Assert.Equal("--read-only", github["args"]![0]!.GetValue<string>());
        Assert.Equal("x", github["env"]!["TOKEN"]!.GetValue<string>());

        var glasstake = json["mcpServers"]!["glasstake"]!;
        Assert.Equal("stdio", glasstake["type"]!.GetValue<string>());
        Assert.Equal(Server, glasstake["command"]!.GetValue<string>());
        Assert.Empty(glasstake["args"]!.AsArray());
    }

    [Fact]
    public void A_file_is_backed_up_before_it_is_changed()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(DesktopFile)!);
        const string original = """{ "mcpServers": { "files": { "command": "files.exe", "args": [] } } }""";
        File.WriteAllText(DesktopFile, original);

        var result = ClaudeConnect.Connect(Server, _home, Now).Single(r => r.Client == ClaudeClient.ClaudeDesktop);

        Assert.Equal(ConnectStatus.Added, result.Status);
        Assert.Equal(DesktopFile + ".glasstake-backup-20261213-103000", result.Backup);
        Assert.Equal(original, File.ReadAllText(result.Backup!));
        Assert.Equal("files.exe", Load(DesktopFile)["mcpServers"]!["files"]!["command"]!.GetValue<string>());

        //Claude Desktop's entries have no "type".
        Assert.Null(Load(DesktopFile)["mcpServers"]!["glasstake"]!["type"]);
    }

    [Fact]
    public void Connecting_twice_changes_nothing_the_second_time()
    {
        Directory.CreateDirectory(Path.Combine(_home.UserProfile, ".claude"));
        Directory.CreateDirectory(Path.Combine(_home.AppData, "Claude"));

        var first = ClaudeConnect.Connect(Server, _home, Now);
        var code = File.ReadAllText(CodeFile);
        var desktop = File.ReadAllText(DesktopFile);

        var second = ClaudeConnect.Connect(Server, _home, Now.AddMinutes(1));

        Assert.Equal(ConnectStatus.Added, first.Single(r => r.Client == ClaudeClient.ClaudeCode).Status);
        Assert.Equal(ConnectStatus.Added, first.Single(r => r.Client == ClaudeClient.ClaudeDesktop).Status);
        Assert.All(second.Where(r => r.Client != ClaudeClient.ClaudeDesktopStore), r => Assert.Equal(ConnectStatus.Unchanged, r.Status));
        Assert.Equal(code, File.ReadAllText(CodeFile));
        Assert.Equal(desktop, File.ReadAllText(DesktopFile));

        //New files need no backup, and the unchanged second run makes none.
        Assert.Empty(Backups(CodeFile));
        Assert.Empty(Backups(DesktopFile));
    }

    [Fact]
    public void An_entry_of_an_older_install_is_updated_and_keeps_its_environment()
    {
        File.WriteAllText(CodeFile, """
            { "mcpServers": { "glasstake": { "type": "stdio", "command": "D:\\dev\\Glasstake.Mcp.exe", "args": [], "env": { "DOTNET_ROOT": "C:\\dotnet" } } } }
            """);

        var result = ClaudeConnect.Connect(Server, _home, Now).Single(r => r.Client == ClaudeClient.ClaudeCode);

        Assert.Equal(ConnectStatus.Updated, result.Status);
        Assert.Equal(@"D:\dev\Glasstake.Mcp.exe", result.PreviousCommand);
        Assert.NotNull(result.Backup);

        var glasstake = Load(CodeFile)["mcpServers"]!["glasstake"]!;
        Assert.Equal(Server, glasstake["command"]!.GetValue<string>());
        Assert.Equal(@"C:\dotnet", glasstake["env"]!["DOTNET_ROOT"]!.GetValue<string>());
    }

    [Fact]
    public void The_Store_build_is_found_in_its_package_folder()
    {
        Directory.CreateDirectory(Path.Combine(_home.LocalAppData, "Packages", "Claude_pzs8sxrjxfjjc"));
        Directory.CreateDirectory(Path.Combine(_home.LocalAppData, "Packages", "Microsoft.WindowsTerminal_8wekyb3d8bbwe"));

        var files = ClaudeConnect.Files(_home);
        var store = Assert.Single(files, f => f.Client == ClaudeClient.ClaudeDesktopStore);
        Assert.True(store.Installed);
        Assert.Equal(StoreFile(), store.Path);

        var result = ClaudeConnect.Connect(Server, _home, Now).Single(r => r.Client == ClaudeClient.ClaudeDesktopStore);

        Assert.Equal(ConnectStatus.Added, result.Status);
        Assert.Equal(Server, Load(StoreFile())["mcpServers"]!["glasstake"]!["command"]!.GetValue<string>());

        //The installer build is not there; its folder is not created.
        Assert.Equal(ConnectStatus.NotInstalled, ClaudeConnect.Connect(Server, _home, Now).Single(r => r.Client == ClaudeClient.ClaudeDesktop).Status);
        Assert.False(Directory.Exists(Path.Combine(_home.AppData, "Claude")));
    }

    [Fact]
    public void A_file_Glasstake_cannot_keep_intact_is_left_alone()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(DesktopFile)!);
        const string commented = """
            {
              // my servers
              "mcpServers": {}
            }
            """;
        File.WriteAllText(DesktopFile, commented);
        File.WriteAllText(CodeFile, """{ "mcpServers": [] }""");

        var results = ClaudeConnect.Connect(Server, _home, Now);

        Assert.Equal(ConnectStatus.Failed, results.Single(r => r.Client == ClaudeClient.ClaudeDesktop).Status);
        Assert.Equal(ConnectStatus.Failed, results.Single(r => r.Client == ClaudeClient.ClaudeCode).Status);
        Assert.NotNull(results.Single(r => r.Client == ClaudeClient.ClaudeCode).Error);
        Assert.Equal(commented, File.ReadAllText(DesktopFile));
        Assert.Equal("""{ "mcpServers": [] }""", File.ReadAllText(CodeFile));
        Assert.Empty(Backups(DesktopFile));
    }

    [Fact]
    public void A_second_backup_in_the_same_second_gets_its_own_name()
    {
        File.WriteAllText(CodeFile, "{}");
        ClaudeConnect.Connect(Server, _home, Now);

        var result = ClaudeConnect.Connect(@"C:\Other\Glasstake.Mcp.exe", _home, Now).Single(r => r.Client == ClaudeClient.ClaudeCode);

        Assert.Equal(ConnectStatus.Updated, result.Status);
        Assert.Equal(CodeFile + ".glasstake-backup-20261213-103000-2", result.Backup);
        Assert.Equal(2, Backups(CodeFile).Length);
    }

    [Fact]
    public void Text_of_other_settings_is_not_escaped()
    {
        File.WriteAllText(CodeFile, """{ "note": "Grüße & <tags> + 'quotes'" }""");

        ClaudeConnect.Connect(Server, _home, Now);

        Assert.Contains("Grüße & <tags> + 'quotes'", File.ReadAllText(CodeFile));
    }

    [Fact]
    public void CLAUDE_CONFIG_DIR_moves_Claude_Codes_file()
    {
        var dir = Path.Combine(_root, "custom-claude");
        Directory.CreateDirectory(dir);

        var file = Assert.Single(ClaudeConnect.Files(_home with { ClaudeConfigDir = dir }), f => f.Client == ClaudeClient.ClaudeCode);

        Assert.True(file.Installed);
        Assert.Equal(Path.Combine(dir, ".claude.json"), file.Path);
    }
}
