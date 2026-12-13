using System.Net;
using System.Text;
using System.Text.Json;
using Glasstake.Publish;
using Xunit;

namespace Glasstake.Publish.Tests;

public class PublishPlannerTests
{
    private static readonly Func<string, string?> NoEnvironment = _ => null;

    private static Dictionary<string, JsonElement> Json(string json) => JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!;

    private static PublishVideo Video(string settings = "{ \"guide\": \"docs/guides/export\" }") =>
        new("export", "Export an invoice", "2.0.0", "docs-repo", "docs/videos/export.mp4", Json(settings));

    /// <summary>
    /// A check.json as glasstake check --reshoot writes it (camelCase, statuses in lower case).
    /// </summary>
    private static string CheckJson(string status = "changed", string? reshoot = null) => $$"""
        {
          "registry": "glasstake.json",
          "created": "2026-12-13T10:00:00Z",
          "videos": [
            {
              "id": "export",
              "title": "Export an invoice",
              "status": "{{status}}",
              "reasons": [
                { "source": "structure", "effect": "changed", "kind": "moved", "note": "Export moved to the File menu", "stepId": "open" },
                { "source": "structure", "effect": "unchanged", "kind": "found", "note": "same" }
              ],
              "reports": { "structure": "export/drift.html" },
              "warnings": []
              {{(reshoot == null ? "" : ", \"reshoot\": " + reshoot)}}
            }
          ]
        }
        """;

    private const string CleanReshoot = """
        { "state": "pending-approval", "take": "t", "version": "v", "folder": "f", "export": "export/export.mp4", "clean": true,
          "summary": "3 of 4 edits carried over\nDropped: caption on removed step",
          "privacy": { "scanned": true, "findings": 1, "open": 0, "items": ["low"] } }
        """;

    private const string OpenFindings = """
        { "state": "pending-approval", "export": "export/export.mp4", "clean": true, "summary": "ok",
          "privacy": { "scanned": true, "findings": 2, "open": 1, "items": ["p1 email high a***@b.com 0.5–1.0 s"] } }
        """;

    private static (string Folder, PublishPlanner.CheckEntry Entry) Check(DocsRemote remote, string json, bool guide = true)
    {
        File.WriteAllText(Path.Combine(remote.Out, "check.json"), json);
        remote.Write("export/export.mp4", "video");

        if (guide)
        {
            remote.Write("export/guide/guide.md", "# Export");
            remote.Write("export/guide/images/01-open.png", "png");
        }

        return (remote.Out, Assert.Single(PublishPlanner.ReadCheck(remote.Out)));
    }

    [Fact]
    public void Publish_plan_takes_the_reshoot_and_guide_from_the_check()
    {
        using var remote = new DocsRemote();
        var (folder, entry) = Check(remote, CheckJson(reshoot: CleanReshoot));

        var plan = PublishPlanner.Plan(Video(), entry, folder, environment: NoEnvironment);

        Assert.Null(plan.Skipped);
        var request = Assert.IsType<PublishRequest>(plan.Request);
        Assert.Equal(["docs/videos/export.mp4", "docs/guides/export/guide.md", "docs/guides/export/images/01-open.png"], request.Files.Select(s => s.Destination));
        Assert.Equal(Path.Combine(remote.Out, "export", "export.mp4"), request.Files[0].Source);
        Assert.Equal(["docs/guides/export/images"], request.Owned);
        Assert.True(request.Notes.PrivacyClean);
        Assert.Equal("No private data found (1 low finding(s) only).", request.Notes.Privacy);
        Assert.Equal(["moved (step open): Export moved to the File menu", "Re-shoot: 3 of 4 edits carried over", "Re-shoot: Dropped: caption on removed step"], request.Notes.Changes);
        Assert.Equal("2.0.0", request.Notes.AppVersion);
    }

    [Fact]
    public void Publish_plan_reads_the_guide_and_its_privacy_warning_from_the_check()
    {
        using var remote = new DocsRemote();
        var reshoot = """
            { "state": "pending-approval", "export": "export/export.mp4", "clean": true, "summary": "ok",
              "privacy": { "scanned": true, "findings": 0, "open": 0, "items": [] },
              "guide": { "path": "export/elsewhere/guide.md", "steps": 1, "images": 0, "changed": 1, "redacted": 0, "privacyWarning": "1 finding still visible in 01-open.png" } }
            """;
        var (folder, entry) = Check(remote, CheckJson(reshoot: reshoot), guide: false);
        remote.Write("export/elsewhere/guide.md", "# Export");

        var refused = PublishPlanner.Plan(Video(), entry, folder, environment: NoEnvironment);
        var accepted = PublishPlanner.Plan(Video(), entry, folder, acceptPrivacy: true, environment: NoEnvironment);

        Assert.Contains("Guide: 1 finding still visible", refused.Skipped);
        Assert.Equal(Path.Combine(remote.Out, "export", "elsewhere", "guide.md"), accepted.Request!.Files[1].Source);
    }

    [Fact]
    public void Publish_plan_publishes_the_video_when_the_guide_failed()
    {
        using var remote = new DocsRemote();
        var reshoot = """
            { "state": "pending-approval", "export": "export/export.mp4", "clean": true, "summary": "ok",
              "privacy": { "scanned": true, "findings": 0, "open": 0, "items": [] },
              "guide": { "steps": 0, "images": 0, "changed": 0, "redacted": 0, "error": "no frames" } }
            """;
        var (folder, entry) = Check(remote, CheckJson(reshoot: reshoot), guide: false);

        var plan = PublishPlanner.Plan(Video(), entry, folder, environment: NoEnvironment);

        Assert.Equal(["docs/videos/export.mp4"], plan.Request!.Files.Select(s => s.Destination));
        Assert.Contains(plan.Warnings, w => w.Contains("no frames"));
    }

    [Theory]
    [InlineData("unchanged", null, "unchanged in the check")]
    [InlineData("broken", null, "broken in the check")]
    [InlineData("changed", null, "not re-shot")]
    [InlineData("changed", """{ "state": "failed", "clean": false, "summary": "the app did not start" }""", "the app did not start")]
    public void Publish_plan_skips_what_is_not_a_re_shot_version(string status, string? reshoot, string reason)
    {
        using var remote = new DocsRemote();
        var (folder, entry) = Check(remote, CheckJson(status, reshoot));

        var plan = PublishPlanner.Plan(Video(), entry, folder, environment: NoEnvironment);

        Assert.Null(plan.Request);
        Assert.Contains(reason, plan.Skipped);
    }

    [Fact]
    public void Publish_plan_needs_acceptance_for_open_privacy_findings()
    {
        using var remote = new DocsRemote();
        var (folder, entry) = Check(remote, CheckJson(reshoot: OpenFindings));

        var refused = PublishPlanner.Plan(Video(), entry, folder, environment: NoEnvironment);
        var accepted = PublishPlanner.Plan(Video(), entry, folder, acceptPrivacy: true, environment: NoEnvironment);

        Assert.Null(refused.Request);
        Assert.Contains("1 private finding(s)", refused.Skipped);
        Assert.Contains("accept", refused.Skipped);
        Assert.NotNull(accepted.Request);
        Assert.False(accepted.Request!.Notes.PrivacyClean);
        Assert.Contains("a***@b.com", accepted.Request.Notes.Privacy);
    }

    [Fact]
    public void Publish_plan_with_files_by_hand_needs_privacy_acceptance()
    {
        using var remote = new DocsRemote();
        var sources = new PublishSources(remote.Write("mine.mp4", "v"), Guide: null);

        var refused = PublishPlanner.Plan(Video(), null, null, sources, environment: NoEnvironment);
        var accepted = PublishPlanner.Plan(Video(), null, null, sources, acceptPrivacy: true, environment: NoEnvironment);

        Assert.Contains("Not scanned", refused.Skipped);
        var file = Assert.Single(accepted.Request!.Files);
        Assert.Equal("docs/videos/export.mp4", file.Destination);
        Assert.Empty(accepted.Request.Notes.Changes);
    }

    [Fact]
    public void Publish_plan_warns_about_files_without_a_place()
    {
        using var remote = new DocsRemote();
        var (folder, entry) = Check(remote, CheckJson(reshoot: CleanReshoot));
        remote.Write("export/export.gif", "gif");

        var plan = PublishPlanner.Plan(Video("{}"), entry, folder, environment: NoEnvironment);

        Assert.Single(plan.Request!.Files);
        Assert.Contains(plan.Warnings, w => w.Contains("publish.gif"));
        Assert.Contains(plan.Warnings, w => w.Contains("publish.guide"));
    }

    [Fact]
    public void Publish_plan_links_the_ci_run()
    {
        var environment = new Dictionary<string, string> { ["GITHUB_SERVER_URL"] = "https://github.com", ["GITHUB_REPOSITORY"] = "acme/app", ["GITHUB_RUN_ID"] = "99" };

        Assert.Equal("https://github.com/acme/app/actions/runs/99", PublishPlanner.RunUrl(environment.GetValueOrDefault));
        Assert.Null(PublishPlanner.RunUrl(NoEnvironment));
    }

    [Fact]
    public void Publish_plan_takes_the_build_from_the_environment()
    {
        using var remote = new DocsRemote();
        var (folder, entry) = Check(remote, CheckJson(reshoot: CleanReshoot));
        var actions = new Dictionary<string, string> { ["GITHUB_SHA"] = "0123456789abcdef0123456789abcdef01234567" };
        var own = new Dictionary<string, string>(actions) { ["GLASSTAKE_BUILD"] = " 2.0.0-rc1 \nsecond line" };

        Assert.Equal("0123456789abcdef0123456789abcdef01234567", PublishPlanner.Plan(Video(), entry, folder, environment: actions.GetValueOrDefault).Request!.Notes.Build);
        Assert.Equal("2.0.0-rc1", PublishPlanner.Plan(Video(), entry, folder, environment: own.GetValueOrDefault).Request!.Notes.Build);
        Assert.Null(PublishPlanner.Plan(Video(), entry, folder, environment: NoEnvironment).Request!.Notes.Build);
    }

    [Fact]
    public async Task Publish_from_a_check_end_to_end_then_nothing_on_the_second_run()
    {
        using var remote = new DocsRemote();
        var (folder, entry) = Check(remote, CheckJson(reshoot: CleanReshoot));
        var api = new FakePullRequests();
        var video = Video("{ \"guide\": \"docs/guides/export\", \"github\": \"acme/docs\" }");

        var plan = PublishPlanner.Plan(video, entry, folder, environment: NoEnvironment);
        var target = PublishPlanner.Target(video, remote.Checkout, api, NoEnvironment);
        var first = await target.PublishAsync(plan.Request!);
        var second = await target.PublishAsync(PublishPlanner.Plan(video, entry, folder, environment: NoEnvironment).Request!);

        Assert.Equal(PublishState.Opened, first.State);
        Assert.Equal(PublishState.Unchanged, second.State);
        Assert.Contains("Export moved to the File menu", api.Creates[0].Body);
        Assert.Contains("Re-shoot: 3 of 4 edits carried over", api.Creates[0].Body);
    }

    [Fact]
    public void Publish_latest_check_is_the_newest_run_folder()
    {
        using var remote = new DocsRemote();
        var runs = Path.Combine(remote.Root, "glasstake-runs");
        var old = Directory.CreateDirectory(Path.Combine(runs, "2026-12-01 10-00-00")).FullName;
        var newer = Directory.CreateDirectory(Path.Combine(runs, "2026-12-13 10-00-00")).FullName;
        Directory.CreateDirectory(Path.Combine(runs, "2026-12-14 empty"));
        File.WriteAllText(Path.Combine(old, "check.json"), "{}");
        File.WriteAllText(Path.Combine(newer, "check.json"), "{}");
        File.SetLastWriteTimeUtc(Path.Combine(old, "check.json"), DateTime.UtcNow.AddDays(-2));

        Assert.Equal(newer, PublishPlanner.LatestCheck(runs));
        Assert.Null(PublishPlanner.LatestCheck(Path.Combine(remote.Root, "none")));
    }
}

public class PublishSettingsTests
{
    private static Dictionary<string, JsonElement> Json(string json) => JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!;

    [Fact]
    public void Publish_settings_have_defaults()
    {
        var settings = DocsRepoSettings.Parse("docs\\videos\\export.mp4", null);

        Assert.Equal("docs/videos/export.mp4", settings.Path);
        Assert.Equal("origin", settings.Remote);
        Assert.Null(settings.Base);
        Assert.Equal("glasstake/export", settings.BranchFor("export"));
        Assert.False(settings.Draft);
    }

    [Fact]
    public void Publish_settings_refuse_tokens_in_the_registry()
    {
        var ex = Assert.Throws<PublishException>(() => DocsRepoSettings.Parse("a.mp4", Json("{ \"token\": \"ghp_x\" }")));

        Assert.Contains("tokens never go into files", ex.Message);
        Assert.DoesNotContain("ghp_x", ex.Message);
    }

    [Fact]
    public void Publish_settings_report_every_problem()
    {
        var ex = Assert.Throws<PublishException>(() => DocsRepoSettings.Parse("../outside.mp4",
            Json("{ \"guid\": \"x\", \"github\": \"not a repo\", \"branch\": \"-bad\", \"draft\": \"yes\", \"tokenVariable\": \"ghp_abc-123\", \"gif\": \"/abs.gif\" }")));

        Assert.Contains("publish.path", ex.Message);
        Assert.Contains("publish.guid: unknown setting", ex.Message);
        Assert.Contains("publish.github", ex.Message);
        Assert.Contains("publish.branch", ex.Message);
        Assert.Contains("publish.draft", ex.Message);
        Assert.Contains("publish.tokenVariable", ex.Message);
        Assert.Contains("publish.gif", ex.Message);
    }

    [Fact]
    public void Publish_settings_need_a_place_for_the_files()
    {
        var ex = Assert.Throws<PublishException>(() => DocsRepoSettings.Parse(null, Json("{ \"github\": \"acme/docs\" }")));

        Assert.Contains("give path", ex.Message);
    }

    [Fact]
    public void Publish_unknown_target_is_an_error()
    {
        var ex = Assert.Throws<PublishException>(() => PublishPlanner.Target(new PublishVideo("v", "V", null, "youtube", "a.mp4", null), "."));

        Assert.Contains("\"youtube\" is not supported", ex.Message);
    }

    [Theory]
    [InlineData("https://github.com/acme/docs.git", "acme/docs")]
    [InlineData("https://github.com/acme/docs", "acme/docs")]
    [InlineData("https://x-access-token:abc@github.com/acme/docs.git", "acme/docs")]
    [InlineData("git@github.com:acme/docs.git", "acme/docs")]
    [InlineData("ssh://git@github.com/acme/my.docs", "acme/my.docs")]
    [InlineData("https://gitlab.com/acme/docs.git", null)]
    [InlineData("/tmp/docs.git", null)]
    public void Publish_github_repository_from_the_remote(string url, string? expected)
    {
        Assert.Equal(expected, GitHubPullRequests.RepositoryOf(url));
    }

    [Fact]
    public void Publish_git_messages_hide_credentials()
    {
        Assert.Equal("fatal: https://***@github.com/acme/docs.git not found", Git.Redact("fatal: https://x-access-token:secret@github.com/acme/docs.git not found"));
    }
}

public class PublishGitHubApiTests
{
    /// <summary>
    /// Answers like GitHub and records what was sent.
    /// </summary>
    private sealed class Handler(Func<HttpRequestMessage, string, (HttpStatusCode, string)> answer) : HttpMessageHandler
    {
        public List<(HttpMethod Method, string Url, string Body, string? Auth)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content == null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add((request.Method, request.RequestUri!.ToString(), body, request.Headers.Authorization?.ToString()));
            var (status, json) = answer(request, body);
            return new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }
    }

    [Fact]
    public async Task Publish_github_api_finds_creates_and_updates()
    {
        var handler = new Handler((request, _) => request.Method.Method switch
        {
            "GET" => (HttpStatusCode.OK, "[]"),
            "POST" => (HttpStatusCode.Created, """{ "number": 7, "html_url": "https://github.com/acme/docs/pull/7", "title": "T", "body": "B" }"""),
            _ => (HttpStatusCode.OK, """{ "number": 7, "html_url": "https://github.com/acme/docs/pull/7", "title": "T2", "body": "B2" }""")
        });
        var api = new GitHubPullRequests("secret-token", null, handler);

        Assert.Null(await api.FindOpenAsync("acme/docs", "glasstake/export"));
        var created = await api.CreateAsync("acme/docs", "glasstake/export", "main", "T", "B", true);
        var updated = await api.UpdateAsync("acme/docs", 7, "T2", "B2");

        Assert.Equal(7, created.Number);
        Assert.Equal("https://github.com/acme/docs/pull/7", created.Url);
        Assert.Equal("T2", updated.Title);
        Assert.Equal("https://api.github.com/repos/acme/docs/pulls?state=open&head=acme%3Aglasstake%2Fexport&per_page=10", handler.Requests[0].Url);
        Assert.Equal("https://api.github.com/repos/acme/docs/pulls", handler.Requests[1].Url);
        Assert.Equal(HttpMethod.Patch, handler.Requests[2].Method);
        Assert.Equal("https://api.github.com/repos/acme/docs/pulls/7", handler.Requests[2].Url);
        Assert.All(handler.Requests, a => Assert.Equal("Bearer secret-token", a.Auth));

        using var sent = JsonDocument.Parse(handler.Requests[1].Body);
        Assert.Equal("glasstake/export", sent.RootElement.GetProperty("head").GetString());
        Assert.Equal("main", sent.RootElement.GetProperty("base").GetString());
        Assert.True(sent.RootElement.GetProperty("draft").GetBoolean());
    }

    [Fact]
    public async Task Publish_github_api_errors_say_what_to_fix()
    {
        var api = new GitHubPullRequests("t", "https://ghe.example.com/api/v3", new Handler((_, _) => (HttpStatusCode.Forbidden, """{ "message": "Resource not accessible by integration" }""")));

        var ex = await Assert.ThrowsAsync<PublishException>(() => api.FindOpenAsync("acme/docs", "b"));

        Assert.Contains("403 Resource not accessible by integration", ex.Message);
        Assert.Contains("token", ex.Message);
    }

    [Fact]
    public async Task Publish_github_refusing_actions_pull_requests_names_the_repository_setting()
    {
        var api = new GitHubPullRequests("t", null, new Handler((_, _) => (HttpStatusCode.Forbidden, """{ "message": "GitHub Actions is not permitted to create or approve pull requests." }""")));

        var ex = await Assert.ThrowsAsync<PublishException>(() => api.CreateAsync("acme/docs", "glasstake/export", "main", "t", "b", false));

        Assert.Contains("403 GitHub Actions is not permitted", ex.Message);
        Assert.Contains("Allow GitHub Actions to create and approve pull requests", ex.Message);
    }
}

public class PublishRunTests
{
    private static readonly Func<string, string?> NoEnvironment = _ => null;

    private static PublishVideo Video(string id) =>
        new(id, id, null, "docs-repo", $"docs/videos/{id}.mp4", JsonSerializer.Deserialize<Dictionary<string, JsonElement>>("{ \"github\": \"acme/docs\" }"));

    [Fact]
    public async Task Publish_run_goes_on_after_a_failing_video_and_sets_the_exit_code()
    {
        using var remote = new DocsRemote();
        File.WriteAllText(Path.Combine(remote.Out, "check.json"), """
            { "videos": [
              { "id": "good", "status": "changed", "reshoot": { "state": "pending-approval", "export": "good/good.mp4", "summary": "ok",
                "privacy": { "scanned": true, "findings": 0, "open": 0, "items": [] } } },
              { "id": "private", "status": "changed", "reshoot": { "state": "pending-approval", "export": "private/private.mp4", "summary": "ok",
                "privacy": { "scanned": true, "findings": 1, "open": 1, "items": ["iban"] } } },
              { "id": "same", "status": "unchanged" },
              { "id": "gone", "status": "changed", "reshoot": { "state": "pending-approval", "export": "gone/missing.mp4", "summary": "ok",
                "privacy": { "scanned": true, "findings": 0, "open": 0, "items": [] } } }
            ] }
            """);
        remote.Write("good/good.mp4", "good");
        remote.Write("private/private.mp4", "private");
        var api = new FakePullRequests();
        var bad = new PublishVideo("broken-settings", "x", null, "docs-repo", "../x.mp4", null);

        var outcomes = await Publisher.PublishAsync([Video("good"), Video("private"), Video("same"), Video("gone"), bad], remote.Checkout, remote.Out, api: api, environment: NoEnvironment);

        Assert.Equal(PublishState.Opened, outcomes[0].Result?.State);
        Assert.Contains("1 private finding(s)", outcomes[1].Skipped);
        Assert.True(outcomes[1].NeedsPerson);
        Assert.Contains("unchanged", outcomes[2].Skipped);
        Assert.False(outcomes[2].NeedsPerson);
        Assert.Contains("no file to publish", outcomes[3].Skipped);
        Assert.Contains("publish.path", outcomes[4].Error);
        Assert.Equal(1, Publisher.ExitCode(outcomes));
        Assert.Equal(2, Publisher.ExitCode(outcomes.Take(3).ToList()));
        Assert.Equal(0, Publisher.ExitCode([outcomes[0], outcomes[2]]));
        Assert.StartsWith("good: opened: Opened pull request #41", outcomes[0].Describe());
    }
}
