using System.Text;

namespace Glasstake.Publish;

/// <summary>
/// The pull request description: what changed in the app and the video, the files with links to before and after,
/// and the privacy result. Written for the person who approves (merges) it. Same input, same text, so re-running a
/// publish does not touch an unchanged pull request.
/// </summary>
public static class PublishBody
{
    /// <param name="Web">https://github.com or the Enterprise host.</param>
    /// <param name="Repository">owner/name.</param>
    /// <param name="BaseCommit">The base branch's commit the change was made against (before links).</param>
    /// <param name="Commit">The branch's commit (after links).</param>
    public sealed record Links(string Web, string Repository, string BaseCommit, string Commit)
    {
        public string Blob(string commit, string path) => $"{Web}/{Repository}/blob/{commit}/{string.Join('/', path.Split('/').Select(Uri.EscapeDataString))}";
    }

    public const int ChangesShown = 15;

    internal static string Build(PublishRequest request, IReadOnlyList<DocsRepoTarget.Change> changes, Links links, string baseBranch)
    {
        var text = new StringBuilder();
        var notes = request.Notes;

        text.Append($"Glasstake re-made **{Escape(request.Title)}**");
        text.Append(notes.VersionText != null ? $" for app version {Escape(notes.VersionText)}" : "");
        text.Append($". Review the video and the guide below; merging this pull request publishes them to `{baseBranch}`.\n\n");

        text.Append("### What changed\n\n");

        if (notes.Changes.Count == 0)
            text.Append("- No details from the check (published by hand).\n");

        foreach (var change in notes.Changes.Take(ChangesShown))
            text.Append("- ").Append(Escape(change)).Append('\n');

        if (notes.Changes.Count > ChangesShown)
            text.Append($"- … and {notes.Changes.Count - ChangesShown} more\n");

        text.Append("\n### Files\n\n| File | Change | Before | After |\n|---|---|---|---|\n");

        foreach (var change in changes)
        {
            var before = change.Kind == 'A' ? "–" : $"[{baseBranch}]({links.Blob(links.BaseCommit, change.Path)})";
            var after = change.Kind == 'D' ? "–" : $"[this branch]({links.Blob(links.Commit, change.Path)})";
            text.Append($"| `{change.Path}` | {Verb(change.Kind).ToLowerInvariant()} | {before} | {after} |\n");
        }

        var guide = changes.FirstOrDefault(f => f.Kind != 'D' && (f.Path.EndsWith("/guide.md", StringComparison.OrdinalIgnoreCase) || f.Path.Equals("guide.md", StringComparison.OrdinalIgnoreCase)));

        if (guide != null)
            text.Append($"\nRead the new guide: [{guide.Path}]({links.Blob(links.Commit, guide.Path)})\n");

        text.Append("\n### Privacy\n\n");
        text.Append(notes.PrivacyClean ? "✅ " : "⚠️ ");
        text.Append(Escape(notes.Privacy ?? "Unknown: this video was not scanned by Glasstake. Check it for private data before merging."));
        text.Append('\n');

        if (!notes.PrivacyClean)
            text.Append("\nThe person who published this accepted the privacy result. Look at every frame before merging.\n");

        var build = notes.Build != null ? $" from build `{Escape(notes.Build)}`" : "";

        if (notes.RunUrl != null)
            text.Append($"\n<sub>Made by Glasstake{build} in [this run]({notes.RunUrl}) (check report and re-shoot artifacts).</sub>\n");
        else
            text.Append($"\n<sub>Made by Glasstake{build}.</sub>\n");

        return text.ToString();
    }

    internal static string Verb(char kind) => kind switch
    {
        'A' => "Added",
        'D' => "Removed",
        _ => "Changed"
    };

    /// <summary>
    /// Keeps text from the app or the check from breaking the Markdown table or pinging people.
    /// </summary>
    internal static string Escape(string text) => text.Replace("\r", "").Replace("\n", " ").Replace("|", "\\|").Replace("@", "@​");
}
