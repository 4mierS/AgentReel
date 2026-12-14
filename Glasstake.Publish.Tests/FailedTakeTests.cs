using System.Text.Json;
using Glasstake.Publish;
using Xunit;

namespace Glasstake.Publish.Tests;

/// <summary>
/// F1 (P2): a guide made from a take whose steps failed (written only with --allow-failed, marked in guide.md) is not
/// published unless publish is forced too; then it goes out with a warning.
/// </summary>
public class FailedTakeTests
{
    private static readonly Func<string, string?> NoEnvironment = _ => null;

    private static PublishVideo Video() =>
        new("export", "Export an invoice", "2.0.0", "docs-repo", "docs/videos/export.mp4",
            JsonSerializer.Deserialize<Dictionary<string, JsonElement>>("{ \"guide\": \"docs/guides/export\" }"));

    private const string FailedGuide = """
        <!-- Made by Glasstake from the shot list "export". It is made again on every re-shoot: change the shot list or its captions, not this file. -->

        <!-- Glasstake: failed take; steps that did not play: name, ok -->

        # Export

        > **Warning: this guide is incomplete.**

        """;

    [Fact]
    public void The_marker_lists_the_failed_steps()
    {
        Assert.Equal(["name", "ok"], PublishPlanner.FailedSteps(FailedGuide.Replace("\r\n", "\n")));
        Assert.Equal(["name", "ok"], PublishPlanner.FailedSteps(FailedGuide.Replace("\n", "\r\n")));
        Assert.Null(PublishPlanner.FailedSteps("# Export\n\n## 1. Open\n"));
    }

    [Fact]
    public void A_guide_of_a_failed_take_by_hand_is_refused_unless_allowed()
    {
        using var remote = new DocsRemote();
        remote.Write("guide/guide.md", FailedGuide);
        var sources = new PublishSources(Guide: Path.Combine(remote.Out, "guide"));

        var refused = PublishPlanner.Plan(Video(), null, null, sources, acceptPrivacy: true, environment: NoEnvironment);

        Assert.Null(refused.Request);
        Assert.True(refused.NeedsPerson);
        Assert.StartsWith(PublishPlanner.FailedTakeSkip, refused.Skipped);
        Assert.Contains("steps \"name\", \"ok\" did not play", refused.Skipped);
        Assert.Contains("--allow-failed", refused.Skipped);

        var allowed = PublishPlanner.Plan(Video(), null, null, sources, acceptPrivacy: true, environment: NoEnvironment, allowFailed: true);

        Assert.NotNull(allowed.Request);
        Assert.Contains(allowed.Warnings, w => w.Contains("did not play") && w.Contains("allowed"));
    }

    [Fact]
    public async Task A_failed_guide_from_the_check_needs_a_person()
    {
        using var remote = new DocsRemote();
        File.WriteAllText(Path.Combine(remote.Out, "check.json"), """
            { "videos": [ { "id": "export", "status": "changed", "reasons": [],
              "reshoot": { "state": "pending-approval", "export": "export/export.mp4", "clean": true, "summary": "ok",
                "privacy": { "scanned": true, "findings": 0, "open": 0, "items": [] },
                "guide": { "path": "export/guide/guide.md" } } } ] }
            """);
        remote.Write("export/export.mp4", "video");
        remote.Write("export/guide/guide.md", FailedGuide);

        var outcomes = await Publisher.PublishAsync([Video()], remote.Checkout, remote.Out, dryRun: true, environment: NoEnvironment);

        var outcome = Assert.Single(outcomes);
        Assert.Null(outcome.Result);
        Assert.StartsWith(PublishPlanner.FailedTakeSkip, outcome.Skipped);
        Assert.Equal(2, Publisher.ExitCode(outcomes));
    }
}
