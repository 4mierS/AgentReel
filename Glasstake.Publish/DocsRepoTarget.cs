using System.Text;

namespace Glasstake.Publish;

/// <summary>
/// Publishes into a git docs repository: the files are copied into a temporary worktree of the docs checkout,
/// committed on Glasstake's branch for the video (glasstake/&lt;id&gt;), pushed, and a pull request is opened. The pull
/// request is the approval step: nothing reaches the base branch until a person merges it.
/// The user's checkout itself is never switched or changed (only a worktree next to it).
/// Idempotent: when the base branch already has the same bytes nothing happens; when the branch already has them, the
/// open pull request is reused; new files go on top of the existing branch (never force-pushed).
/// </summary>
public sealed class DocsRepoTarget : IPublishTarget
{
    private readonly DocsRepoSettings _settings;
    private readonly string _registryFolder;
    private readonly IPullRequestApi? _api;
    private readonly Func<string, string?> _environment;

    /// <param name="registryFolder">The folder <see cref="DocsRepoSettings.Repo"/> is relative to.</param>
    /// <param name="api">The pull request API; null = GitHub with a token from the environment (or none: push only).</param>
    /// <param name="environment">Reads environment variables (tests pass a fake).</param>
    public DocsRepoTarget(DocsRepoSettings settings, string registryFolder, IPullRequestApi? api = null, Func<string, string?>? environment = null)
    {
        _settings = settings;
        _registryFolder = Path.GetFullPath(registryFolder);
        _api = api;
        _environment = environment ?? Environment.GetEnvironmentVariable;
    }

    public string Name => DocsRepoSettings.TargetName;

    /// <summary>
    /// The token for pushing and the API, from the environment only.
    /// </summary>
    internal string? Token()
    {
        var names = _settings.TokenVariable != null ? [_settings.TokenVariable] : DocsRepoSettings.DefaultTokenVariables;
        return names.Select(_environment).FirstOrDefault(f => !string.IsNullOrWhiteSpace(f))?.Trim();
    }

    public async Task<PublishResult> PublishAsync(PublishRequest request, CancellationToken cancellationToken = default)
    {
        if (request.Files.Count == 0)
            return new PublishResult(request.VideoId, PublishState.Skipped, "There are no files to publish.", []);

        foreach (var file in request.Files)
            if (!File.Exists(file.Source))
                throw new PublishException($"'{file.Source}' does not exist (it should go to {file.Destination}).");

        var duplicate = request.Files.GroupBy(g => g.Destination, StringComparer.OrdinalIgnoreCase).FirstOrDefault(f => f.Count() > 1);

        if (duplicate != null)
            throw new PublishException($"Two files go to {duplicate.Key}.");

        var repo = await RepositoryRootAsync();
        var token = Token();
        var git = new Git(repo);
        var remoteUrl = (await git.TryAsync("remote", "get-url", _settings.Remote)) is { Ok: true } remote
            ? remote.Text.Trim()
            : throw new PublishException($"The docs repository '{repo}' has no remote '{_settings.Remote}'.");

        var github = _settings.GitHub ?? GitHubPullRequests.RepositoryOf(remoteUrl, WebHost());
        git = new Git(repo, await AuthConfigAsync(git, remoteUrl, token));

        var baseBranch = _settings.Base ?? await DefaultBranchAsync(git) ?? "main";
        var branch = _settings.BranchFor(request.VideoId);

        if (!DocsRepoSettings.IsBranchName(branch))
            throw new PublishException($"'{branch}' is not a valid branch name; set publish.branch.");

        var refs = $"refs/glasstake/{Guid.NewGuid():N}";
        var baseRef = refs + "/base";
        var branchRef = refs + "/branch";
        var worktree = Path.Combine(Path.GetTempPath(), "glasstake-publish", Guid.NewGuid().ToString("N")[..12]);

        try
        {
            await git.RunAsync("fetch", "--quiet", "--no-tags", _settings.Remote, $"+refs/heads/{baseBranch}:{baseRef}");
            var branchExists = (await git.TryAsync("fetch", "--quiet", "--no-tags", _settings.Remote, $"+refs/heads/{branch}:{branchRef}")).Ok;

            Directory.CreateDirectory(Path.GetDirectoryName(worktree)!);
            await git.RunAsync("worktree", "add", "--quiet", "--detach", worktree, branchExists ? branchRef : baseRef);
            var work = git.In(worktree);

            var paths = Write(worktree, request);

            foreach (var path in paths)
                await work.RunAsync("add", "--all", "--force", "--", path);

            var baseSha = await work.RunAsync("rev-parse", baseRef);
            var changes = await DiffAsync(work, baseRef, paths);

            if (changes.Count == 0)
                return new PublishResult(request.VideoId, PublishState.Unchanged,
                    $"The docs repository already has these files on {baseBranch}: nothing to publish.", [], branch);

            //The same build's take already waits on the branch (or was merged): keep it. A new take of the same build has
            //new bytes (capture timing) but shows the same thing, so committing it would only churn the pull request.
            var build = request.Notes.Build;
            var sameBuild = branchExists && build != null && await PendingBuildAsync(work, branchRef) == build;

            if (sameBuild)
            {
                changes = await DiffAsync(work, baseRef, paths, branchRef);

                if (changes.Count == 0)
                    return new PublishResult(request.VideoId, PublishState.Unchanged,
                        $"{baseBranch} already has the take of build {Short(build!)}: nothing to publish.", [], branch);
            }

            var changed = changes.Select(s => s.Path).ToList();

            if (request.DryRun)
                return new PublishResult(request.VideoId, PublishState.DryRun,
                    sameBuild
                        ? $"The take of build {Short(build!)} already waits on {branch}; would keep it and only make sure its pull request into {baseBranch} is open."
                        : $"Would commit {Count(changes)} on {branch} and open a pull request into {baseBranch} of {github ?? remoteUrl}.", changed, branch);

            var newCommit = !sameBuild && (await DiffAsync(work, "HEAD", paths)).Count > 0;

            if (newCommit)
                await CommitAsync(work, request, changes);

            var commit = await work.RunAsync("rev-parse", sameBuild ? branchRef : "HEAD");

            if (newCommit || !branchExists)
                await work.RunAsync("push", "--quiet", _settings.Remote, $"HEAD:refs/heads/{branch}");

            var api = _api ?? (token != null && github != null ? new GitHubPullRequests(token, ApiUrl()) : null);

            if (api == null || github == null)
            {
                var why = github == null ? "the remote is not on GitHub (set publish.github)" : "no token in " + string.Join(", ", _settings.TokenVariable != null ? [_settings.TokenVariable] : DocsRepoSettings.DefaultTokenVariables);
                return new PublishResult(request.VideoId, PublishState.Pushed,
                    $"Pushed {Count(changes)} to {branch}; open a pull request into {baseBranch} by hand ({why}).", changed, branch, commit);
            }

            var title = $"Glasstake: update \"{request.Title}\"";
            var body = PublishBody.Build(request, changes, new PublishBody.Links(WebUrl(), github, baseSha, commit), baseBranch);
            var open = await api.FindOpenAsync(github, branch, cancellationToken);

            if (open == null)
            {
                var created = await api.CreateAsync(github, branch, baseBranch, title, body, _settings.Draft, cancellationToken);
                return new PublishResult(request.VideoId, PublishState.Opened,
                    $"Opened pull request #{created.Number} with {Count(changes)}. Merging it publishes them.", changed, branch, commit, created.Url, created.Number);
            }

            if (sameBuild)
                return new PublishResult(request.VideoId, PublishState.Unchanged,
                    $"The take of build {Short(build!)} already waits for approval in pull request #{open.Number}; the new take of the same build is not committed.", changed, branch, commit, open.Url, open.Number);

            if (!newCommit && open.Body == body && open.Title == title)
                return new PublishResult(request.VideoId, PublishState.Unchanged,
                    $"These files already wait for approval in pull request #{open.Number}.", changed, branch, commit, open.Url, open.Number);

            var updated = await api.UpdateAsync(github, open.Number, title, body, cancellationToken);
            return new PublishResult(request.VideoId, PublishState.Updated,
                newCommit
                    ? $"Added a commit with {Count(changes)} to pull request #{updated.Number}."
                    : $"Refreshed the description of pull request #{updated.Number}.",
                changed, branch, commit, updated.Url, updated.Number);
        }
        finally
        {
            await git.TryAsync("worktree", "remove", "--force", worktree);
            await git.TryAsync("worktree", "prune");
            await git.TryAsync("update-ref", "-d", baseRef);
            await git.TryAsync("update-ref", "-d", branchRef);

            try
            {
                if (Directory.Exists(worktree))
                    Directory.Delete(worktree, true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                //A leftover temp folder is harmless.
            }
        }
    }

    /// <summary>
    /// One changed path, against the base or against the branch: A(dded), M(odified), D(eleted).
    /// </summary>
    internal sealed record Change(char Kind, string Path);

    private static string Count(IReadOnlyCollection<Change> changes) => changes.Count == 1 ? "1 file" : $"{changes.Count} files";

    /// <summary>
    /// Copies the files into the worktree and removes stale files from owned folders. Returns the paths to stage.
    /// </summary>
    internal static IReadOnlyList<string> Write(string root, PublishRequest request)
    {
        var paths = new List<string>();
        var destinations = new HashSet<string>(request.Files.Select(s => Normalize(s.Destination)), StringComparer.Ordinal);

        foreach (var file in request.Files)
        {
            var destination = Normalize(file.Destination);
            var target = Inside(root, destination);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file.Source, target, true);
            paths.Add(destination);
        }

        foreach (var owned in request.Owned.Select(Normalize).Distinct())
        {
            var folder = Inside(root, owned);

            if (!Directory.Exists(folder))
                continue;

            foreach (var stale in Directory.EnumerateFiles(folder))
            {
                var relative = owned + "/" + Path.GetFileName(stale);

                if (!destinations.Contains(relative))
                {
                    File.Delete(stale);
                    paths.Add(relative);
                }
            }
        }

        return paths;
    }

    private static string Normalize(string path) => path.Replace('\\', '/').Trim('/');

    private static string Inside(string root, string relative)
    {
        var full = Path.GetFullPath(Path.Combine(root, relative));
        var rootFull = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;

        return full.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase) && !relative.Split('/').Contains(".git", StringComparer.OrdinalIgnoreCase)
            ? full
            : throw new PublishException($"'{relative}' is not inside the docs repository.");
    }

    /// <summary>
    /// The staged files against <paramref name="against"/>, or two commits against each other when
    /// <paramref name="other"/> is given; only <paramref name="paths"/>.
    /// </summary>
    private static async Task<IReadOnlyList<Change>> DiffAsync(Git git, string against, IReadOnlyList<string> paths, string? other = null)
    {
        var args = new List<string> { "-c", "core.quotepath=false", "diff", "--no-renames", "--name-status", against };
        args.Add(other ?? "--cached");
        args.Add("--");
        args.AddRange(paths);
        var result = await git.TryAsync(args, CancellationToken.None);

        if (!result.Ok)
            throw new PublishException("git diff failed: " + result.Error);

        return result.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s.Split('\t', 2))
            .Where(w => w.Length == 2)
            .Select(s => new Change(s[0][0], s[1].Trim()))
            .OrderBy(o => o.Path, StringComparer.Ordinal)
            .ToList();
    }

    internal const string BuildTrailer = "Glasstake-Build";

    private static string Short(string build) => build.Length == 40 && build.All(char.IsAsciiHexDigit) ? build[..7] : build;

    /// <summary>
    /// The build of the newest Glasstake commit on the branch (its Glasstake-Build trailer), or null. Looks at the
    /// branch's own history, so a branch that was merged (fast-forward) still names its build.
    /// </summary>
    private static async Task<string?> PendingBuildAsync(Git work, string branchRef)
    {
        var result = await work.TryAsync("log", "-n", "50", $"--format=%(trailers:key={BuildTrailer},valueonly,separator=%x00)", branchRef);

        return result.Ok
            ? result.Text.Split('\n').Select(s => s.Split('\0')[0].Trim()).FirstOrDefault(f => f.Length > 0)
            : null;
    }

    private async Task CommitAsync(Git work, PublishRequest request, IReadOnlyList<Change> changes)
    {
        var message = new StringBuilder($"Glasstake: update \"{request.Title}\"\n\n");

        if (request.Notes.VersionText != null)
            message.Append($"App version {request.Notes.VersionText}.\n");

        foreach (var change in changes)
            message.Append($"{PublishBody.Verb(change.Kind)} {change.Path}\n");

        if (request.Notes.Build != null)
            message.Append($"\n{BuildTrailer}: {request.Notes.Build}\n");

        var args = new List<string>();

        //Use the checkout's identity when it has one (CI usually sets it); otherwise commit as Glasstake.
        if (!(await work.TryAsync("config", "user.email")).Ok)
            args.AddRange(["-c", "user.name=Glasstake", "-c", "user.email=glasstake@users.noreply.github.com"]);

        args.AddRange(["commit", "--quiet", "--no-verify", "-m", message.ToString().TrimEnd()]);
        var result = await work.TryAsync(args, CancellationToken.None);

        if (!result.Ok)
            throw new PublishException("git commit failed: " + (result.Error.Length > 0 ? result.Error : result.Text));
    }

    private async Task<string> RepositoryRootAsync()
    {
        var folder = _settings.Repo == null ? _registryFolder : Path.GetFullPath(Path.Combine(_registryFolder, _settings.Repo));

        if (!Directory.Exists(folder))
            throw new PublishException($"The docs repository '{folder}' does not exist (publish.repo is relative to the registry).");

        var top = await new Git(folder).TryAsync("rev-parse", "--show-toplevel");

        return top.Ok && top.Text.Length > 0
            ? Path.GetFullPath(top.Text)
            : throw new PublishException($"'{folder}' is not in a git repository. Set publish.repo to a checkout of the docs repository.");
    }

    private async Task<string?> DefaultBranchAsync(Git git)
    {
        var result = await git.TryAsync("ls-remote", "--symref", _settings.Remote, "HEAD");

        if (!result.Ok)
            throw new PublishException($"The remote '{_settings.Remote}' cannot be reached: {Git.Redact(result.Error)}");

        var line = result.Text.Split('\n').FirstOrDefault(f => f.StartsWith("ref: refs/heads/", StringComparison.Ordinal));
        return line?["ref: refs/heads/".Length..].Split('\t')[0].Trim();
    }

    /// <summary>
    /// Lets git push over https with the token, unless the checkout already has a credential header (actions/checkout
    /// sets one). Passed as environment configuration, never written to a file.
    /// </summary>
    private async Task<IReadOnlyDictionary<string, string>?> AuthConfigAsync(Git git, string remoteUrl, string? token)
    {
        if (token == null || !remoteUrl.StartsWith("https://" + WebHost() + "/", StringComparison.OrdinalIgnoreCase))
            return null;

        if ((await git.TryAsync("config", "--get-regexp", @"^http\..*extraheader$")).Ok)
            return null;

        var basic = Convert.ToBase64String(Encoding.UTF8.GetBytes("x-access-token:" + token));
        return new Dictionary<string, string> { [$"http.https://{WebHost()}/.extraheader"] = "AUTHORIZATION: basic " + basic };
    }

    private string? ApiUrl() => _settings.ApiUrl ?? _environment("GITHUB_API_URL");

    /// <summary>
    /// The web address of the GitHub server: github.com, or the Enterprise host of <see cref="ApiUrl"/>.
    /// </summary>
    internal string WebUrl()
    {
        var api = ApiUrl();

        if (string.IsNullOrWhiteSpace(api) || api.TrimEnd('/').Equals(GitHubPullRequests.DefaultApi, StringComparison.OrdinalIgnoreCase))
            return "https://github.com";

        var uri = new Uri(api);
        return $"{uri.Scheme}://{uri.Authority}";
    }

    private string WebHost() => new Uri(WebUrl()).Authority;
}
