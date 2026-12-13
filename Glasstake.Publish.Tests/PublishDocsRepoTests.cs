using System.Text.Json;
using Glasstake.Publish;
using Xunit;

namespace Glasstake.Publish.Tests;

public class PublishDocsRepoTests
{
    private const string Repo = "acme/docs";

    private static readonly Func<string, string?> NoEnvironment = _ => null;

    private static DocsRepoSettings Settings(string? extra = null) =>
        DocsRepoSettings.Parse("docs/videos/export.mp4", JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(
            "{ \"guide\": \"docs/guides/export\", \"gif\": \"docs/videos/export.gif\", \"github\": \"" + Repo + "\"" + (extra ?? "") + " }"));

    private static PublishRequest Request(DocsRemote remote, string video = "new video", string? guide = "# Export\n\n![](images/01-open.png)\n", string[]? images = null, bool dryRun = false, string? build = null)
    {
        var files = new List<PublishFile> { new(remote.Write("export.mp4", video), "docs/videos/export.mp4") };

        if (guide != null)
        {
            files.Add(new PublishFile(remote.Write("guide/guide.md", guide), "docs/guides/export/guide.md"));

            foreach (var image in images ?? ["01-open.png"])
                files.Add(new PublishFile(remote.Write("guide/images/" + image, "png " + image), "docs/guides/export/images/" + image));
        }

        var notes = new PublishNotes(["moved (step open): Export moved to the File menu", "Re-shoot: 3 of 4 edits carried over"], "No private data found.", true, "2.0.0", "https://github.com/acme/app/actions/runs/7", build);
        return new PublishRequest("export", "Export an invoice", files, ["docs/guides/export/images"], notes, dryRun);
    }

    [Fact]
    public async Task Publish_opens_a_pull_request_on_its_own_branch()
    {
        using var remote = new DocsRemote();
        var api = new FakePullRequests();
        var head = DocsRemote.Git(remote.Checkout, "rev-parse", "HEAD");

        var result = await new DocsRepoTarget(Settings(), remote.Checkout, api, NoEnvironment).PublishAsync(Request(remote));

        Assert.Equal(PublishState.Opened, result.State);
        Assert.Equal("glasstake/export", result.Branch);
        Assert.Equal(41, result.PullRequestNumber);
        Assert.Equal("https://github.com/acme/docs/pull/41", result.PullRequest);
        Assert.Equal(["docs/guides/export/guide.md", "docs/guides/export/images/01-open.png", "docs/videos/export.mp4"], result.Changed);

        //The files are on the branch, the base is untouched.
        Assert.Equal("new video", remote.OnRemote("glasstake/export", "docs/videos/export.mp4"));
        Assert.Equal("png 01-open.png", remote.OnRemote("glasstake/export", "docs/guides/export/images/01-open.png"));
        Assert.Equal("old video", remote.OnRemote("main", "docs/videos/export.mp4"));
        Assert.Equal(1, remote.CommitsAhead("glasstake/export"));

        var pr = Assert.Single(api.Creates);
        Assert.Equal(Repo, pr.Repository);
        Assert.Equal("glasstake/export", pr.Branch);
        Assert.Equal("main", pr.Base);
        Assert.False(pr.Draft);
        Assert.Contains("Export an invoice", pr.Title);
        Assert.Contains("Export moved to the File menu", pr.Body);
        Assert.Contains("No private data found.", pr.Body);
        Assert.Contains("app version 2.0.0", pr.Body);
        Assert.Contains("https://github.com/acme/app/actions/runs/7", pr.Body);
        Assert.Contains($"https://github.com/{Repo}/blob/{result.Commit}/docs/videos/export.mp4", pr.Body);
        Assert.Contains($"https://github.com/{Repo}/blob/{head}/docs/videos/export.mp4", pr.Body);
        Assert.Contains("Read the new guide", pr.Body);

        //The user's checkout is not switched, changed or left with a worktree.
        Assert.Equal(head, DocsRemote.Git(remote.Checkout, "rev-parse", "HEAD"));
        Assert.Equal("main", DocsRemote.Git(remote.Checkout, "branch", "--show-current"));
        Assert.Equal("", DocsRemote.Git(remote.Checkout, "status", "--porcelain"));
        Assert.Single(DocsRemote.Git(remote.Checkout, "worktree", "list").Split('\n'));
        Assert.Equal("", DocsRemote.Git(remote.Checkout, "for-each-ref", "refs/glasstake"));
    }

    [Fact]
    public async Task Publish_again_with_the_same_files_changes_nothing()
    {
        using var remote = new DocsRemote();
        var api = new FakePullRequests();
        var target = new DocsRepoTarget(Settings(), remote.Checkout, api, NoEnvironment);

        var first = await target.PublishAsync(Request(remote));
        var second = await target.PublishAsync(Request(remote));

        Assert.Equal(PublishState.Opened, first.State);
        Assert.Equal(PublishState.Unchanged, second.State);
        Assert.Equal(first.PullRequestNumber, second.PullRequestNumber);
        Assert.Equal(first.Commit, second.Commit);
        Assert.Single(api.Creates);
        Assert.Empty(api.Updates);
        Assert.Equal(1, remote.CommitsAhead("glasstake/export"));
    }

    [Fact]
    public async Task Publish_new_bytes_adds_a_commit_to_the_same_pull_request()
    {
        using var remote = new DocsRemote();
        var api = new FakePullRequests();
        var target = new DocsRepoTarget(Settings(), remote.Checkout, api, NoEnvironment);

        await target.PublishAsync(Request(remote));
        var result = await target.PublishAsync(Request(remote, video: "newer video"));

        Assert.Equal(PublishState.Updated, result.State);
        Assert.Equal(41, result.PullRequestNumber);
        Assert.Single(api.Creates);
        Assert.Single(api.Updates);
        Assert.Equal(2, remote.CommitsAhead("glasstake/export"));
        Assert.Equal("newer video", remote.OnRemote("glasstake/export", "docs/videos/export.mp4"));
    }

    [Fact]
    public async Task Publish_again_from_the_same_build_keeps_the_pending_take()
    {
        using var remote = new DocsRemote();
        var api = new FakePullRequests();
        var target = new DocsRepoTarget(Settings(), remote.Checkout, api, NoEnvironment);

        var first = await target.PublishAsync(Request(remote, build: "abc123"));

        //A re-run films again: same build, new bytes (capture timing), same guide text.
        var second = await target.PublishAsync(Request(remote, video: "refilmed video", build: "abc123"));

        Assert.Equal(PublishState.Opened, first.State);
        Assert.Equal(PublishState.Unchanged, second.State);
        Assert.Contains("build abc123", second.Message);
        Assert.Equal(first.Commit, second.Commit);
        Assert.Equal(first.PullRequestNumber, second.PullRequestNumber);
        Assert.Equal(first.Changed, second.Changed);
        Assert.Single(api.Creates);
        Assert.Empty(api.Updates);
        Assert.Equal(1, remote.CommitsAhead("glasstake/export"));
        Assert.Equal("new video", remote.OnRemote("glasstake/export", "docs/videos/export.mp4"));
        Assert.Contains("Glasstake-Build: abc123", DocsRemote.Git(remote.Bare, "log", "-1", "--format=%B", "glasstake/export"));
        Assert.Contains("from build `abc123`", api.Creates[0].Body);

        var dry = await target.PublishAsync(Request(remote, video: "refilmed again", build: "abc123", dryRun: true));
        Assert.Equal(PublishState.DryRun, dry.State);
        Assert.Contains("would keep it", dry.Message);
    }

    [Fact]
    public async Task Publish_from_a_new_build_replaces_the_pending_take()
    {
        using var remote = new DocsRemote();
        var api = new FakePullRequests();
        var target = new DocsRepoTarget(Settings(), remote.Checkout, api, NoEnvironment);

        await target.PublishAsync(Request(remote, build: "abc123"));
        var result = await target.PublishAsync(Request(remote, video: "newer video", build: "def456"));

        Assert.Equal(PublishState.Updated, result.State);
        Assert.Single(api.Creates);
        Assert.Equal(2, remote.CommitsAhead("glasstake/export"));
        Assert.Equal("newer video", remote.OnRemote("glasstake/export", "docs/videos/export.mp4"));
        Assert.Contains("Glasstake-Build: def456", DocsRemote.Git(remote.Bare, "log", "-1", "--format=%B", "glasstake/export"));
    }

    [Fact]
    public async Task Publish_from_the_same_build_opens_the_pull_request_a_failed_run_did_not()
    {
        using var remote = new DocsRemote();

        //The first run pushed the branch but could not open the pull request (no token / not allowed).
        var pushed = await new DocsRepoTarget(Settings(), remote.Checkout, null, NoEnvironment).PublishAsync(Request(remote, build: "abc123"));
        Assert.Equal(PublishState.Pushed, pushed.State);

        var api = new FakePullRequests();
        var result = await new DocsRepoTarget(Settings(), remote.Checkout, api, NoEnvironment).PublishAsync(Request(remote, video: "refilmed video", build: "abc123"));

        Assert.Equal(PublishState.Opened, result.State);
        Assert.Equal(pushed.Commit, result.Commit);
        Assert.Equal(1, remote.CommitsAhead("glasstake/export"));
        Assert.Equal("new video", remote.OnRemote("glasstake/export", "docs/videos/export.mp4"));
        Assert.Contains($"blob/{pushed.Commit}/docs/videos/export.mp4", Assert.Single(api.Creates).Body);
    }

    [Fact]
    public async Task Publish_from_the_same_build_after_the_merge_does_nothing()
    {
        using var remote = new DocsRemote();
        var api = new FakePullRequests();
        var target = new DocsRepoTarget(Settings(), remote.Checkout, api, NoEnvironment);
        await target.PublishAsync(Request(remote, build: "abc123"));

        DocsRemote.Git(remote.Checkout, "pull", "--quiet", "origin", "glasstake/export");
        DocsRemote.Git(remote.Checkout, "push", "--quiet", "origin", "main");
        api.Open.Clear();

        var result = await target.PublishAsync(Request(remote, video: "refilmed video", build: "abc123"));

        Assert.Equal(PublishState.Unchanged, result.State);
        Assert.Single(api.Creates);
        Assert.Equal("new video", remote.OnRemote("main", "docs/videos/export.mp4"));
    }

    [Fact]
    public async Task Publish_does_nothing_when_the_base_already_has_the_files()
    {
        using var remote = new DocsRemote();
        var api = new FakePullRequests();

        var result = await new DocsRepoTarget(Settings(), remote.Checkout, api, NoEnvironment).PublishAsync(Request(remote, video: "old video", guide: null));

        Assert.Equal(PublishState.Unchanged, result.State);
        Assert.Empty(result.Changed);
        Assert.False(remote.BranchExists("glasstake/export"));
        Assert.Equal(0, api.Finds);
        Assert.Empty(api.Creates);
    }

    [Fact]
    public async Task Publish_after_the_pull_request_was_merged_does_nothing()
    {
        using var remote = new DocsRemote();
        var api = new FakePullRequests();
        var target = new DocsRepoTarget(Settings(), remote.Checkout, api, NoEnvironment);
        await target.PublishAsync(Request(remote));

        //Someone merges the pull request.
        DocsRemote.Git(remote.Checkout, "pull", "--quiet", "origin", "glasstake/export");
        DocsRemote.Git(remote.Checkout, "push", "--quiet", "origin", "main");
        api.Open.Clear();

        var result = await target.PublishAsync(Request(remote));

        Assert.Equal(PublishState.Unchanged, result.State);
        Assert.Single(api.Creates);
    }

    [Fact]
    public async Task Publish_removes_screenshots_of_dropped_steps()
    {
        using var remote = new DocsRemote();
        var api = new FakePullRequests();
        var target = new DocsRepoTarget(Settings(), remote.Checkout, api, NoEnvironment);
        await target.PublishAsync(Request(remote, images: ["01-open.png", "02-save.png"]));

        //Merge, so the next publish starts from a base with both screenshots.
        DocsRemote.Git(remote.Checkout, "pull", "--quiet", "origin", "glasstake/export");
        DocsRemote.Git(remote.Checkout, "push", "--quiet", "origin", "main");
        api.Open.Clear();
        Directory.Delete(Path.Combine(remote.Out, "guide"), true);

        var result = await target.PublishAsync(Request(remote, guide: "# Export\n\nOne step now.\n", images: ["01-open.png"]));

        Assert.Equal(PublishState.Opened, result.State);
        Assert.Contains("docs/guides/export/images/02-save.png", result.Changed);
        Assert.Null(remote.OnRemote("glasstake/export", "docs/guides/export/images/02-save.png"));
        Assert.Equal("png 01-open.png", remote.OnRemote("glasstake/export", "docs/guides/export/images/01-open.png"));
        Assert.Contains("| `docs/guides/export/images/02-save.png` | removed |", api.Creates[^1].Body);
    }

    [Fact]
    public async Task Publish_dry_run_pushes_nothing()
    {
        using var remote = new DocsRemote();
        var api = new FakePullRequests();

        var result = await new DocsRepoTarget(Settings(), remote.Checkout, api, NoEnvironment).PublishAsync(Request(remote, dryRun: true));

        Assert.Equal(PublishState.DryRun, result.State);
        Assert.Contains("docs/videos/export.mp4", result.Changed);
        Assert.False(remote.BranchExists("glasstake/export"));
        Assert.Empty(api.Creates);
    }

    [Fact]
    public async Task Publish_without_a_token_pushes_the_branch_only()
    {
        using var remote = new DocsRemote();

        var result = await new DocsRepoTarget(Settings(), remote.Checkout, null, NoEnvironment).PublishAsync(Request(remote));

        Assert.Equal(PublishState.Pushed, result.State);
        Assert.Contains("GITHUB_TOKEN", result.Message);
        Assert.True(remote.BranchExists("glasstake/export"));
        Assert.Null(result.PullRequest);
    }

    [Fact]
    public async Task Publish_keeps_commits_people_added_to_the_branch()
    {
        using var remote = new DocsRemote();
        var api = new FakePullRequests();
        var target = new DocsRepoTarget(Settings(), remote.Checkout, api, NoEnvironment);
        await target.PublishAsync(Request(remote));

        //A reviewer fixes a typo in the guide's intro on the branch.
        var reviewer = Path.Combine(remote.Root, "reviewer");
        DocsRemote.Git(remote.Root, "clone", "--quiet", "--branch", "glasstake/export", remote.Bare, reviewer);
        File.WriteAllText(Path.Combine(reviewer, "docs", "guides", "export", "notes.md"), "Reviewer notes\n");
        DocsRemote.Commit(reviewer, "Add notes");
        DocsRemote.Git(reviewer, "push", "--quiet", "origin", "glasstake/export");

        var result = await target.PublishAsync(Request(remote, video: "newer video"));

        Assert.Equal(PublishState.Updated, result.State);
        Assert.Equal("Reviewer notes", remote.OnRemote("glasstake/export", "docs/guides/export/notes.md"));
        Assert.Equal(3, remote.CommitsAhead("glasstake/export"));
    }

    [Fact]
    public async Task Publish_uses_the_configured_branch_base_and_draft()
    {
        using var remote = new DocsRemote();
        DocsRemote.Git(remote.Checkout, "push", "--quiet", "origin", "main:release");
        var api = new FakePullRequests();
        var settings = Settings(", \"branch\": \"docs/glasstake-export\", \"base\": \"release\", \"draft\": true");

        var result = await new DocsRepoTarget(settings, remote.Checkout, api, NoEnvironment).PublishAsync(Request(remote));

        Assert.Equal(PublishState.Opened, result.State);
        Assert.True(remote.BranchExists("docs/glasstake-export"));
        var pr = Assert.Single(api.Creates);
        Assert.Equal("release", pr.Base);
        Assert.True(pr.Draft);
    }

    [Fact]
    public async Task Publish_finds_the_docs_repository_from_a_subfolder_and_relative_repo()
    {
        using var remote = new DocsRemote();
        var api = new FakePullRequests();
        var registryFolder = Path.Combine(remote.Root, "app");
        Directory.CreateDirectory(registryFolder);

        var result = await new DocsRepoTarget(Settings(", \"repo\": \"../docs\""), registryFolder, api, NoEnvironment).PublishAsync(Request(remote));

        Assert.Equal(PublishState.Opened, result.State);
    }

    [Fact]
    public async Task Publish_outside_a_git_repository_explains()
    {
        using var remote = new DocsRemote();
        var folder = Path.Combine(remote.Root, "not-a-repo");
        Directory.CreateDirectory(folder);

        var ex = await Assert.ThrowsAsync<PublishException>(() => new DocsRepoTarget(Settings(), folder, new FakePullRequests(), NoEnvironment).PublishAsync(Request(remote)));

        Assert.Contains("not in a git repository", ex.Message);
    }

    [Fact]
    public void Publish_token_comes_from_the_environment_only()
    {
        var environment = new Dictionary<string, string> { ["GITHUB_TOKEN"] = "from-actions", ["DOCS_TOKEN"] = "from-docs" };

        Assert.Equal("from-actions", new DocsRepoTarget(Settings(), ".", null, environment.GetValueOrDefault).Token());
        Assert.Equal("from-docs", new DocsRepoTarget(Settings(", \"tokenVariable\": \"DOCS_TOKEN\""), ".", null, environment.GetValueOrDefault).Token());
        Assert.Null(new DocsRepoTarget(Settings(), ".", null, NoEnvironment).Token());
    }
}
