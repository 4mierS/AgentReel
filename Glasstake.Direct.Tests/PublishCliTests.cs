using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Glasstake.Cli;
using Glasstake.Direct.Registry;
using Xunit;

namespace Glasstake.Direct.Tests;

/// <summary>
/// glasstake publish end to end without a desktop or network: registry and check.json on disk, a local bare
/// repository as the docs remote (not on GitHub, so the branch is pushed and no pull request is opened).
/// </summary>
public class PublishCliTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "glasstake-publish-cli", Guid.NewGuid().ToString("N")[..10]);

    private string Bare => Path.Combine(_root, "docs.git");

    private string Docs => Path.Combine(_root, "docs");

    private string Out => Path.Combine(_root, "out");

    public PublishCliTests()
    {
        Program.WriteJobSummary = false;
        Directory.CreateDirectory(Out);
        Git(_root, "init", "--quiet", "--bare", "--initial-branch=main", Bare);
        Git(_root, "clone", "--quiet", Bare, Docs);
        Git(Docs, "checkout", "--quiet", "-b", "main");
        File.WriteAllText(Path.Combine(Docs, "README.md"), "# Docs\n");
        File.WriteAllText(Path.Combine(Docs, "glasstake.json"), """
            {
              "videos": [
                { "id": "export", "title": "Export an invoice", "shotList": "shotlists/export",
                  "publish": { "target": "docs-repo", "path": "docs/videos/export.mp4", "guide": "docs/guides/export" } },
                { "id": "settings", "shotList": "shotlists/settings",
                  "publish": { "target": "docs-repo", "path": "docs/videos/settings.mp4" } }
              ]
            }
            """);
        Git(Docs, "add", "--all");
        Git(Docs, "-c", "user.name=Test", "-c", "user.email=test@example.com", "commit", "--quiet", "-m", "Docs");
        Git(Docs, "push", "--quiet", "-u", "origin", "main");

        File.WriteAllText(Path.Combine(Out, "check.json"), """
            {
              "registry": "glasstake.json",
              "videos": [
                { "id": "export", "status": "changed", "reasons": [ { "source": "structure", "effect": "changed", "kind": "moved", "note": "Export moved", "stepId": "open" } ],
                  "reshoot": { "state": "pending-approval", "export": "export/export.mp4", "clean": true, "summary": "4 of 4 edits carried over",
                               "privacy": { "scanned": true, "findings": 0, "open": 0, "items": [] },
                               "guide": { "path": "export/guide/guide.md", "steps": 1, "images": 1, "changed": 2, "redacted": 0 } } },
                { "id": "settings", "status": "unchanged", "reasons": [] }
              ]
            }
            """);
        Directory.CreateDirectory(Path.Combine(Out, "export", "guide", "images"));
        File.WriteAllText(Path.Combine(Out, "export", "export.mp4"), "mp4 bytes");
        File.WriteAllText(Path.Combine(Out, "export", "guide", "guide.md"), "# Export an invoice\n");
        File.WriteAllText(Path.Combine(Out, "export", "guide", "images", "01-open.png"), "png bytes");
    }

    /// <summary>
    /// The approval state check --reshoot would have written for this check folder: export waits for approval.
    /// </summary>
    private string Pending()
    {
        var entry = new ApprovalEntry("export", ApprovalState.Pending, Out, DateTime.Now, "take", "take edit 1", null, Path.Combine(Out, "export", "export.mp4"),
            Path.Combine(Out, "export", "guide", "guide.md"), ["open moved: Export moved"], 12, 3, true, true, "No private data found.", ApprovalMode.Always, null,
            new ApprovalReview(null, null, null));
        var path = Path.Combine(Docs, ApprovalFile.FileName);
        new ApprovalFile { Videos = [entry] }.Save(path);
        return path;
    }

    private async Task Approve() => Assert.Equal(Program.Ok, await Program.RunAsync(["approve", "export", "--registry", Docs, "--by", "test"]));

    [Fact]
    public async Task Publish_command_pushes_the_re_shot_video_once()
    {
        var state = Pending();
        await Approve();

        var first = await Program.RunAsync(["publish", Docs, "--check", Out]);
        var ahead = Git(Bare, "rev-list", "--count", "main..glasstake/export");
        var second = await Program.RunAsync(["publish", Docs, "--check", Out]);

        Assert.Equal(Program.Ok, first);
        Assert.Equal(Program.Ok, second);
        Assert.Equal("1", ahead);
        Assert.Equal("1", Git(Bare, "rev-list", "--count", "main..glasstake/export"));
        Assert.Equal("mp4 bytes", Git(Bare, "show", "glasstake/export:docs/videos/export.mp4"));
        Assert.Equal("png bytes", Git(Bare, "show", "glasstake/export:docs/guides/export/images/01-open.png"));

        //The unchanged video got no branch; the user's checkout stayed on main.
        Assert.NotEqual(0, TryGit(Bare, "rev-parse", "--verify", "--quiet", "refs/heads/glasstake/settings").Code);
        Assert.Equal("main", Git(Docs, "branch", "--show-current"));

        using var outcomes = JsonDocument.Parse(File.ReadAllText(Path.Combine(Out, "publish.json")));
        Assert.Equal(2, outcomes.RootElement.GetArrayLength());

        //The approval state knows it went out.
        var entry = ApprovalFile.Load(state)["export"]!;
        Assert.Equal(ApprovalState.Published, entry.State);
        Assert.Equal("glasstake/export", entry.Publish!.Branch);
    }

    [Fact]
    public async Task Publish_command_publishes_nothing_that_waits_for_approval_or_was_rejected()
    {
        //No state at all: the check's pending version still waits for a decision.
        Assert.Equal(Program.NeedsReview, await Program.RunAsync(["publish", Docs, "--check", Out]));
        Assert.NotEqual(0, TryGit(Bare, "rev-parse", "--verify", "--quiet", "refs/heads/glasstake/export").Code);

        //Pending: waits.
        var state = Pending();
        Assert.Equal(Program.NeedsReview, await Program.RunAsync(["publish", Docs, "--check", Out]));
        Assert.NotEqual(0, TryGit(Bare, "rev-parse", "--verify", "--quiet", "refs/heads/glasstake/export").Code);

        //Rejected: never, and nobody has to act any more.
        Assert.Equal(Program.Ok, await Program.RunAsync(["reject", "export", "--registry", Docs, "--note", "blurry"]));
        Assert.Equal(Program.Ok, await Program.RunAsync(["publish", Docs, "--check", Out]));
        Assert.NotEqual(0, TryGit(Bare, "rev-parse", "--verify", "--quiet", "refs/heads/glasstake/export").Code);
        Assert.Equal(ApprovalState.Rejected, ApprovalFile.Load(state)["export"]!.State);
    }

    [Fact]
    public async Task Publish_command_proposes_a_pending_version_as_a_draft_and_keeps_it_pending()
    {
        var state = Pending();

        //Not on GitHub, so the branch is pushed and no pull request opened; the version still needs a person.
        Assert.Equal(Program.NeedsReview, await Program.RunAsync(["publish", Docs, "--pending", "draft"]));
        Assert.Equal("mp4 bytes", Git(Bare, "show", "glasstake/export:docs/videos/export.mp4"));

        var entry = ApprovalFile.Load(state)["export"]!;
        Assert.Equal(ApprovalState.Pending, entry.State);
        Assert.True(entry.Publish!.Proposal);
        Assert.Equal("glasstake/export", entry.Publish.Branch);

        //The draft flag only goes to pending versions.
        var draft = PublishCommand.Draft(PublishCommand.ToPublish(VideoRegistry.Load(Docs).Videos[0]));
        Assert.True(draft.Settings!["draft"].GetBoolean());
        Assert.Equal("docs/guides/export", draft.Settings["guide"].GetString());
    }

    [Fact]
    public async Task Publish_command_takes_an_approved_version_from_its_own_check_run()
    {
        Pending();
        await Approve();

        //Another check run given by hand: the approved version is not from there.
        var other = Path.Combine(_root, "other");
        Directory.CreateDirectory(other);
        File.Copy(Path.Combine(Out, "check.json"), Path.Combine(other, "check.json"));
        Assert.Equal(Program.NeedsReview, await Program.RunAsync(["publish", Docs, "--check", other, "--video", "export"]));

        //Without --check it uses the approved version's run, even with no run in glasstake-runs.
        Assert.Equal(Program.Ok, await Program.RunAsync(["publish", Docs, "--video", "export"]));
        Assert.Equal("mp4 bytes", Git(Bare, "show", "glasstake/export:docs/videos/export.mp4"));
    }

    [Fact]
    public async Task Publish_command_dry_run_and_errors()
    {
        Pending();
        await Approve();

        Assert.Equal(Program.Ok, await Program.RunAsync(["publish", "--help"]));
        Assert.Equal(Program.Ok, await Program.RunAsync(["publish", Docs, "--check", Out, "--dry-run", "--video", "export"]));
        Assert.NotEqual(0, TryGit(Bare, "rev-parse", "--verify", "--quiet", "refs/heads/glasstake/export").Code);

        Assert.Equal(Program.Error, await Program.RunAsync(["publish", Docs, "--check", Out, "--video", "nope"]));
        Assert.Equal(Program.Error, await Program.RunAsync(["publish", Docs, "--file", "a.mp4"]));
        Assert.Equal(Program.Error, await Program.RunAsync(["publish", Docs, "--bogus"]));

        //Files by hand are never scanned: without --accept-privacy the video waits for a person.
        Assert.Equal(Program.NeedsReview, await Program.RunAsync(["publish", Docs, "--video", "settings", "--file", Path.Combine(Out, "export", "export.mp4")]));
    }

    private static string Git(string folder, params string[] args)
    {
        var result = TryGit(folder, args);
        return result.Code == 0 ? result.Output : throw new InvalidOperationException($"git {string.Join(' ', args)}: {result.Error}");
    }

    private static (int Code, string Output, string Error) TryGit(string folder, params string[] args)
    {
        var info = new ProcessStartInfo("git") { WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };

        foreach (var arg in args)
            info.ArgumentList.Add(arg);

        using var process = Process.Start(info)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output.Result.TrimEnd('\r', '\n'), error.Trim());
    }

    public void Dispose()
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
                File.SetAttributes(file, FileAttributes.Normal);

            Directory.Delete(_root, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
