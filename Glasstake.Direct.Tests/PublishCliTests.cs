using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Glasstake.Cli;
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

    [Fact]
    public async Task Publish_command_pushes_the_re_shot_video_once()
    {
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
    }

    [Fact]
    public async Task Publish_command_dry_run_and_errors()
    {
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
