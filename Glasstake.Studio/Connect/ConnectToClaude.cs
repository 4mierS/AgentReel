using System.IO;
using System.Text;
using System.Windows;
using Glasstake.Core.Connect;
using Glasstake.Studio.Localization;

namespace Glasstake.Studio.Connect;

/// <summary>
/// "Connect to Claude" in Studio: the session window's button and <c>Glasstake.Studio connect</c> (which the installer
/// offers on its last page). Writes the glasstake MCP server into every installed Claude app and shows what changed.
/// </summary>
public static class ConnectToClaude
{
    /// <summary>
    /// Connects and shows the summary (unless <paramref name="quiet"/>). Returns the exit code: 0 when every installed
    /// app is connected, 1 when a file could not be changed or the server is missing, 3 when no Claude app was found.
    /// </summary>
    public static int Run(Window? owner = null, bool quiet = false)
    {
        var server = ClaudeConnect.InstalledServer;

        if (!File.Exists(server))
        {
            if (!quiet)
                Show(owner, Text.Format(Strings.ConnectNoServer, server), MessageBoxImage.Error);

            return 1;
        }

        var results = ClaudeConnect.Connect(server);
        var installed = results.Where(r => r.Status != ConnectStatus.NotInstalled).ToList();
        var failed = installed.Any(r => r.Status == ConnectStatus.Failed);

        if (!quiet)
            Show(owner, Summary(results), installed.Count == 0 ? MessageBoxImage.Warning : failed ? MessageBoxImage.Error : MessageBoxImage.Information);

        return failed ? 1 : installed.Count == 0 ? 3 : 0;
    }

    /// <summary>
    /// One paragraph per app: what happened, the file and the backup.
    /// </summary>
    public static string Summary(IReadOnlyList<ConnectResult> results)
    {
        var text = new StringBuilder();

        foreach (var result in results)
        {
            //A missing Store build is not worth a line when the installer build is there, and vice versa.
            if (result.Status == ConnectStatus.NotInstalled && results.Any(r => r.Client != result.Client && Same(r.Client, result.Client) && r.Status != ConnectStatus.NotInstalled))
                continue;

            var name = Name(result.Client);

            text.AppendLine(result.Status switch
            {
                ConnectStatus.Added => Text.Format(Strings.ConnectAdded, name),
                ConnectStatus.Updated => Text.Format(Strings.ConnectUpdated, name, result.PreviousCommand),
                ConnectStatus.Unchanged => Text.Format(Strings.ConnectUnchanged, name),
                ConnectStatus.NotInstalled => Text.Format(Strings.ConnectNotInstalled, name),
                _ => Text.Format(Strings.ConnectFailed, name, result.Error)
            });

            if (result.Status != ConnectStatus.NotInstalled)
                text.AppendLine(Text.Format(Strings.ConnectFile, result.Path));

            if (result.Backup is { } backup)
                text.AppendLine(Text.Format(Strings.ConnectBackup, backup));

            text.AppendLine();
        }

        text.Append(results.All(r => r.Status == ConnectStatus.NotInstalled) ? Strings.ConnectNoClaude : Strings.ConnectRestart);

        return text.ToString();
    }

    private static bool Same(ClaudeClient a, ClaudeClient b) => a != ClaudeClient.ClaudeCode && b != ClaudeClient.ClaudeCode;

    private static string Name(ClaudeClient client) => client switch
    {
        ClaudeClient.ClaudeCode => Strings.ConnectClaudeCode,
        ClaudeClient.ClaudeDesktop => Strings.ConnectClaudeDesktop,
        _ => Strings.ConnectClaudeDesktopStore
    };

    private static void Show(Window? owner, string text, MessageBoxImage image)
    {
        if (owner is null)
            MessageBox.Show(text, Strings.ConnectTitle, MessageBoxButton.OK, image);
        else
            MessageBox.Show(owner, text, Strings.ConnectTitle, MessageBoxButton.OK, image);
    }
}
