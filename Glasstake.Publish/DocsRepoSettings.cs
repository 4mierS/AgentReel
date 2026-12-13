using System.Text.Json;
using System.Text.RegularExpressions;

namespace Glasstake.Publish;

/// <summary>
/// The registry's <c>publish</c> entry for the <c>docs-repo</c> target (docs/publish.md). Paths inside the docs
/// repository use forward slashes and are relative to its root; <see cref="Repo"/> is relative to the registry.
/// </summary>
/// <param name="Path">Where the MP4 goes, e.g. <c>docs/videos/export.mp4</c>.</param>
/// <param name="Gif">Where the GIF goes, if the video has one.</param>
/// <param name="Guide">The folder for guide.md and images/, if the video has a guide.</param>
/// <param name="Repo">The docs repository's local checkout; null = the git repository that holds the registry.</param>
/// <param name="Remote">The remote to push to.</param>
/// <param name="Base">The branch the pull request goes into; null = the remote's default branch.</param>
/// <param name="Branch">The branch Glasstake commits to; null = <c>glasstake/&lt;video id&gt;</c>.</param>
/// <param name="GitHub">owner/name for the pull request API; null = taken from the remote's URL.</param>
/// <param name="ApiUrl">GitHub's REST API (GitHub Enterprise: https://host/api/v3); null = GITHUB_API_URL or api.github.com.</param>
/// <param name="TokenVariable">The environment variable with the token; null = GLASSTAKE_GITHUB_TOKEN, GITHUB_TOKEN, GH_TOKEN.</param>
/// <param name="Draft">Open the pull request as a draft.</param>
public sealed record DocsRepoSettings(
    string? Path,
    string? Gif = null,
    string? Guide = null,
    string? Repo = null,
    string Remote = "origin",
    string? Base = null,
    string? Branch = null,
    string? GitHub = null,
    string? ApiUrl = null,
    string? TokenVariable = null,
    bool Draft = false)
{
    public const string TargetName = "docs-repo";

    public static readonly IReadOnlyList<string> DefaultTokenVariables = ["GLASSTAKE_GITHUB_TOKEN", "GITHUB_TOKEN", "GH_TOKEN"];

    private static readonly string[] Known = ["gif", "guide", "repo", "remote", "base", "branch", "github", "apiUrl", "tokenVariable", "draft"];

    private static readonly Regex OwnerName = new("^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$", RegexOptions.CultureInvariant);

    /// <summary>
    /// Reads the entry. <paramref name="settings"/> are the keys besides <c>target</c> and <c>path</c>, as the registry
    /// keeps them. Every problem is reported at once.
    /// </summary>
    /// <exception cref="PublishException">The entry breaks the schema.</exception>
    public static DocsRepoSettings Parse(string? path, IReadOnlyDictionary<string, JsonElement>? settings, string where = "publish")
    {
        var errors = new List<string>();
        settings ??= new Dictionary<string, JsonElement>();

        string? Text(string key)
        {
            if (!settings.TryGetValue(key, out var value) || value.ValueKind == JsonValueKind.Null)
                return null;

            if (value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(value.GetString()))
            {
                errors.Add($"{where}.{key}: must be a non-empty string.");
                return null;
            }

            return value.GetString()!.Trim();
        }

        foreach (var key in settings.Keys)
        {
            if (key.Equals("token", StringComparison.OrdinalIgnoreCase) || key.Contains("password", StringComparison.OrdinalIgnoreCase) || key.Equals("secret", StringComparison.OrdinalIgnoreCase))
                errors.Add($"{where}.{key}: tokens never go into files. Put the token in an environment variable (GITHUB_TOKEN, or name it with tokenVariable).");
            else if (!Known.Contains(key, StringComparer.Ordinal))
                errors.Add($"{where}.{key}: unknown setting for the {TargetName} target (known: path, {string.Join(", ", Known)}).");
        }

        var draft = false;

        if (settings.TryGetValue("draft", out var draftValue))
        {
            if (draftValue.ValueKind is JsonValueKind.True or JsonValueKind.False)
                draft = draftValue.GetBoolean();
            else
                errors.Add($"{where}.draft: must be true or false.");
        }

        var result = new DocsRepoSettings(
            RepoPath(path, where + ".path", errors),
            RepoPath(Text("gif"), where + ".gif", errors),
            RepoPath(Text("guide"), where + ".guide", errors),
            Text("repo"),
            Text("remote") ?? "origin",
            Text("base"),
            Text("branch"),
            Text("github"),
            Text("apiUrl"),
            Text("tokenVariable"),
            draft);

        if (result.Path == null && result.Gif == null && result.Guide == null)
            errors.Add($"{where}: give path (the MP4), gif or guide: where the files go in the docs repository.");

        if (result.GitHub != null && !OwnerName.IsMatch(result.GitHub))
            errors.Add($"{where}.github: use owner/name, e.g. acme/docs.");

        if (result.Branch != null && !IsBranchName(result.Branch))
            errors.Add($"{where}.branch: \"{result.Branch}\" is not a valid branch name.");

        if (result.Base != null && !IsBranchName(result.Base))
            errors.Add($"{where}.base: \"{result.Base}\" is not a valid branch name.");

        if (result.TokenVariable != null && !Regex.IsMatch(result.TokenVariable, "^[A-Za-z_][A-Za-z0-9_]*$"))
            errors.Add($"{where}.tokenVariable: the name of an environment variable (letters, digits, _), not the token itself.");

        return errors.Count == 0 ? result : throw new PublishException("The publish settings are not valid:" + string.Concat(errors.Select(s => "\n  - " + s)));
    }

    /// <summary>
    /// The branch for a video: <see cref="Branch"/> or glasstake/&lt;id&gt;.
    /// </summary>
    public string BranchFor(string videoId) => Branch ?? "glasstake/" + videoId;

    /// <summary>
    /// A path inside the docs repository: relative, forward slashes, no '..'.
    /// </summary>
    private static string? RepoPath(string? value, string where, List<string> errors)
    {
        if (value == null)
            return null;

        var path = value.Trim().Replace('\\', '/').Trim('/');

        if (path.Length == 0 || System.IO.Path.IsPathRooted(value) || path.Contains(':') || path.Split('/').Any(a => a is ".." or "." or "" || a.Equals(".git", StringComparison.OrdinalIgnoreCase)))
        {
            errors.Add($"{where}: \"{value}\" must be a path inside the docs repository (relative, no '..', not in .git).");
            return null;
        }

        return path;
    }

    internal static bool IsBranchName(string name) =>
        Regex.IsMatch(name, @"^[A-Za-z0-9._/-]+$") && !name.StartsWith('-') && !name.StartsWith('/') && !name.EndsWith('/') &&
        !name.EndsWith(".lock", StringComparison.Ordinal) && !name.Contains("..") && !name.Contains("//") && !name.EndsWith('.');
}
