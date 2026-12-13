using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Glasstake.Core.Connect;

/// <summary>
/// The Claude apps whose MCP configuration Glasstake can write.
/// </summary>
public enum ClaudeClient
{
    /// <summary>Claude Code, user scope: <c>%USERPROFILE%\.claude.json</c> (or <c>$CLAUDE_CONFIG_DIR\.claude.json</c>).</summary>
    ClaudeCode,

    /// <summary>Claude Desktop from the installer: <c>%APPDATA%\Claude\claude_desktop_config.json</c>.</summary>
    ClaudeDesktop,

    /// <summary>Claude Desktop from the Microsoft Store: <c>%LOCALAPPDATA%\Packages\Claude_*\LocalCache\Roaming\Claude\claude_desktop_config.json</c>.</summary>
    ClaudeDesktopStore
}

public enum ConnectStatus
{
    /// <summary>The glasstake entry was added; all other servers were kept.</summary>
    Added,

    /// <summary>A glasstake entry pointed somewhere else (an older install or a dev build) and now points at this one.</summary>
    Updated,

    /// <summary>The entry was already right; the file was not touched.</summary>
    Unchanged,

    /// <summary>The app is not installed for this user; nothing was written.</summary>
    NotInstalled,

    /// <summary>The file could not be read or written (or is not JSON Glasstake can keep intact); nothing was written.</summary>
    Failed
}

/// <summary>
/// One configuration file of one Claude app.
/// </summary>
public sealed record ClaudeConfigFile(ClaudeClient Client, string Path, bool Installed);

/// <summary>
/// What connecting did to one configuration file.
/// </summary>
/// <param name="PreviousCommand">The command of the glasstake entry before an update.</param>
/// <param name="Backup">The copy of the file made before it was changed.</param>
public sealed record ConnectResult(ClaudeClient Client, string Path, ConnectStatus Status, string? PreviousCommand = null, string? Backup = null, string? Error = null)
{
    public bool Changed => Status is ConnectStatus.Added or ConnectStatus.Updated;
}

/// <summary>
/// The folders where the Claude apps keep their configuration. <see cref="Current"/> for this user; tests pass their own.
/// </summary>
public sealed record ClaudeHome(string UserProfile, string AppData, string LocalAppData, string? ClaudeConfigDir = null)
{
    public static ClaudeHome Current => new(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR") is { Length: > 0 } dir ? dir : null);
}

/// <summary>
/// "Connect to Claude": writes the <c>glasstake</c> MCP server entry into Claude Code's user configuration and into
/// Claude Desktop's configuration (installer and Store build), pointing at the installed <c>Glasstake.Mcp.exe</c>.
/// Other servers and all other settings are kept; a file is backed up before it is changed; running it again
/// changes nothing; a file that is not plain JSON (comments, a root that is not an object) is left alone.
/// </summary>
public static class ClaudeConnect
{
    public const string ServerName = "glasstake";
    public const string ServerExe = "Glasstake.Mcp.exe";

    private const string DesktopFile = "claude_desktop_config.json";

    private static readonly JsonSerializerOptions Write = new()
    {
        WriteIndented = true,
        //Keep other people's text as it was (no \u escapes for umlauts, quotes or plus signs).
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly JsonDocumentOptions Read = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Disallow };

    /// <summary>
    /// <c>Glasstake.Mcp.exe</c> next to the running program (Studio and the server are installed in one folder).
    /// </summary>
    public static string InstalledServer => Path.Combine(AppContext.BaseDirectory, ServerExe);

    /// <summary>
    /// The configuration files of the Claude apps, and whether each app is installed for this user.
    /// Claude Code counts as installed when <c>.claude.json</c> or the <c>.claude</c> folder exists; Claude Desktop when
    /// its <c>Claude</c> folder exists; the Store build when its package folder exists (one entry per package folder).
    /// </summary>
    public static IReadOnlyList<ClaudeConfigFile> Files(ClaudeHome home)
    {
        var files = new List<ClaudeConfigFile>();

        var codeFolder = home.ClaudeConfigDir ?? home.UserProfile;
        var code = Path.Combine(codeFolder, ".claude.json");
        files.Add(new ClaudeConfigFile(ClaudeClient.ClaudeCode, code,
            File.Exists(code) || Directory.Exists(home.ClaudeConfigDir ?? Path.Combine(home.UserProfile, ".claude"))));

        var desktop = Path.Combine(home.AppData, "Claude");
        files.Add(new ClaudeConfigFile(ClaudeClient.ClaudeDesktop, Path.Combine(desktop, DesktopFile), Directory.Exists(desktop)));

        var packages = Path.Combine(home.LocalAppData, "Packages");
        var stores = Directory.Exists(packages)
            ? Directory.GetDirectories(packages, "Claude_*").Order(StringComparer.OrdinalIgnoreCase).ToList()
            : [];

        if (stores.Count == 0)
            files.Add(new ClaudeConfigFile(ClaudeClient.ClaudeDesktopStore, Path.Combine(packages, "Claude_*", "LocalCache", "Roaming", "Claude", DesktopFile), false));

        foreach (var store in stores)
            files.Add(new ClaudeConfigFile(ClaudeClient.ClaudeDesktopStore, Path.Combine(store, "LocalCache", "Roaming", "Claude", DesktopFile), true));

        return files;
    }

    /// <summary>
    /// Connects every installed Claude app to <paramref name="server"/> (default: <see cref="InstalledServer"/>).
    /// </summary>
    public static IReadOnlyList<ConnectResult> Connect(string? server = null, ClaudeHome? home = null, DateTime? now = null)
    {
        server ??= InstalledServer;
        var time = now ?? DateTime.Now;

        return Files(home ?? ClaudeHome.Current).Select(f => f.Installed
            ? Connect(f, server, time)
            : new ConnectResult(f.Client, f.Path, ConnectStatus.NotInstalled)).ToList();
    }

    /// <summary>
    /// Writes the glasstake entry into one file: backup first, then the new content through a temporary file.
    /// </summary>
    public static ConnectResult Connect(ClaudeConfigFile file, string server, DateTime now)
    {
        try
        {
            var existing = File.Exists(file.Path) ? File.ReadAllText(file.Path) : null;
            var merge = Merge(existing, file.Client, server);

            if (merge.Error is { } error)
                return new ConnectResult(file.Client, file.Path, ConnectStatus.Failed, Error: error);

            if (merge.Json is null)
                return new ConnectResult(file.Client, file.Path, ConnectStatus.Unchanged);

            Directory.CreateDirectory(Path.GetDirectoryName(file.Path)!);

            string? backup = null;

            if (existing is not null)
            {
                backup = BackupPath(file.Path, now);
                File.Copy(file.Path, backup);
            }

            var temporary = file.Path + ".glasstake.tmp";
            File.WriteAllText(temporary, merge.Json);
            File.Move(temporary, file.Path, true);

            return new ConnectResult(file.Client, file.Path, merge.PreviousCommand is null ? ConnectStatus.Added : ConnectStatus.Updated, merge.PreviousCommand, backup);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new ConnectResult(file.Client, file.Path, ConnectStatus.Failed, Error: ex.Message);
        }
    }

    /// <summary>
    /// <c>&lt;file&gt;.glasstake-backup-yyyyMMdd-HHmmss</c>, with a number added if that name is taken.
    /// </summary>
    internal static string BackupPath(string path, DateTime now)
    {
        var name = $"{path}.glasstake-backup-{now:yyyyMMdd-HHmmss}";
        var candidate = name;

        for (var number = 2; File.Exists(candidate); number++)
            candidate = $"{name}-{number}";

        return candidate;
    }

    /// <summary>
    /// The result of merging the glasstake entry into a configuration file's text.
    /// </summary>
    /// <param name="Json">The new text, or null when nothing changes (or on an error).</param>
    /// <param name="PreviousCommand">The command of an existing glasstake entry that was replaced.</param>
    internal sealed record MergeResult(string? Json, string? PreviousCommand, string? Error);

    /// <summary>
    /// Adds or updates <c>mcpServers.glasstake</c> in <paramref name="existing"/> (null or blank: a new file) and keeps
    /// everything else. An existing glasstake entry keeps its other fields (env, for example); command, args and, for
    /// Claude Code, type are set.
    /// </summary>
    internal static MergeResult Merge(string? existing, ClaudeClient client, string server)
    {
        JsonObject root;

        if (string.IsNullOrWhiteSpace(existing))
            root = [];
        else
        {
            JsonNode? parsed;

            try
            {
                parsed = JsonNode.Parse(existing, documentOptions: Read);
            }
            catch (JsonException ex)
            {
                return new MergeResult(null, null, $"The file is not plain JSON ({ex.Message}). Add the glasstake server by hand.");
            }

            if (parsed is not JsonObject obj)
                return new MergeResult(null, null, "The file does not hold a JSON object. Add the glasstake server by hand.");

            root = obj;
        }

        if (root["mcpServers"] is { } servers && servers is not JsonObject)
            return new MergeResult(null, null, "\"mcpServers\" is not a JSON object. Add the glasstake server by hand.");

        var list = root["mcpServers"] as JsonObject;

        if (list is null)
        {
            list = [];
            root["mcpServers"] = list;
        }

        var current = list[ServerName] as JsonObject;
        var previous = current?["command"]?.GetValueKind() == JsonValueKind.String ? current["command"]!.GetValue<string>() : null;
        var before = current?.ToJsonString();

        var entry = current is null ? [] : (JsonObject)current.DeepClone();

        if (client == ClaudeClient.ClaudeCode)
            entry["type"] = "stdio";

        entry["command"] = server;
        entry["args"] = new JsonArray();

        if (before is not null && before == entry.ToJsonString())
            return new MergeResult(null, null, null);

        list[ServerName] = entry;

        return new MergeResult(root.ToJsonString(Write) + Environment.NewLine, current is null ? null : previous ?? "", null);
    }
}
