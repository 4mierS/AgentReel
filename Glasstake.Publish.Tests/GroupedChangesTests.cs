using Glasstake.Publish;
using Xunit;

namespace Glasstake.Publish.Tests;

/// <summary>
/// Q1: the pull request lists one line per change (check.json "changes"), and names the version of the re-shot build
/// next to the published one.
/// </summary>
public class GroupedChangesTests
{
    private static readonly Func<string, string?> NoEnvironment = _ => null;

    private const string Check = """
        {
          "videos": [
            {
              "id": "export",
              "status": "changed",
              "appVersion": "1.1.0",
              "publishedVersion": "1.0.0",
              "reasons": [
                { "source": "structure", "effect": "changed", "kind": "changed", "note": "name \"Customer\" → \"Client\".", "stepId": "customer" },
                { "source": "visual", "effect": "changed", "kind": "looks-different", "note": "Looks different in 4 areas.", "stepId": "open", "areas": [ { "x": 20, "y": 61, "width": 167, "height": 26 } ] },
                { "source": "visual", "effect": "changed", "kind": "looks-different", "note": "Looks different in 4 areas.", "stepId": "save", "areas": [ { "x": 20, "y": 61, "width": 167, "height": 26 } ] }
              ],
              "changes": [
                { "source": "structure", "effect": "changed", "kind": "changed", "note": "name \"Customer\" → \"Client\".", "steps": [ "customer" ] },
                { "source": "visual", "effect": "changed", "kind": "looks-different", "note": "Looks different in 4 areas.", "steps": [ "open", "customer", "save", "saved" ] },
                { "source": "registry", "effect": "changed", "kind": "note", "note": "Video-wide.", "steps": [] },
                { "source": "visual", "effect": "unchanged", "kind": "same", "note": "x", "steps": [ "a" ] }
              ],
              "reshoot": { "state": "pending-approval", "export": "export/export.mp4", "clean": true, "summary": "ok",
                "privacy": { "scanned": true, "findings": 0, "open": 0, "items": [] } }
            }
          ]
        }
        """;

    private static string Folder(string json)
    {
        var folder = Path.Combine(Path.GetTempPath(), "glasstake-q1-publish", Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(Path.Combine(folder, "export"));
        File.WriteAllText(Path.Combine(folder, "check.json"), json);
        File.WriteAllText(Path.Combine(folder, "export", "export.mp4"), "video");
        return folder;
    }

    private static PublishVideo Video(string? appVersion = "1.0.0") =>
        new("export", "Save an invoice as PNG", appVersion, "docs-repo", "docs/videos/export.mp4", null);

    [Fact]
    public void Changes_are_read_one_line_each_with_their_steps()
    {
        var entry = Assert.Single(PublishPlanner.ReadCheck(Folder(Check)));

        Assert.Equal(
        [
            "changed (step customer): name \"Customer\" → \"Client\".",
            "looks-different (steps open, customer, save and saved): Looks different in 4 areas.",
            "note: Video-wide."
        ], entry.Reasons);
        Assert.Equal(("1.1.0", "1.0.0"), (entry.AppVersion, entry.PublishedVersion));
    }

    [Fact]
    public void A_check_without_changes_still_reads_its_reasons()
    {
        var old = Check[..Check.IndexOf("\"changes\"", StringComparison.Ordinal)] + "\"x\": 0 } ] }";
        var entry = Assert.Single(PublishPlanner.ReadCheck(Folder(old)));

        Assert.Equal(3, entry.Reasons.Count);
        Assert.Equal("looks-different (step open): Looks different in 4 areas.", entry.Reasons[1]);
    }

    [Fact]
    public void The_pull_request_names_the_old_and_the_new_app_version()
    {
        var folder = Folder(Check);
        var plan = PublishPlanner.Plan(Video(), Assert.Single(PublishPlanner.ReadCheck(folder)), folder, environment: NoEnvironment);
        var request = Assert.IsType<PublishRequest>(plan.Request);

        Assert.Equal(("1.1.0", "1.0.0", "1.0.0 → 1.1.0"), (request.Notes.AppVersion, request.Notes.PreviousAppVersion, request.Notes.VersionText));

        var body = PublishBody.Build(request, [new DocsRepoTarget.Change('M', "docs/videos/export.mp4")], new PublishBody.Links("https://github.com", "acme/docs", "a", "b"), "main");
        Assert.StartsWith("Glasstake re-made **Save an invoice as PNG** for app version 1.0.0 → 1.1.0.", body);
        Assert.Contains("- looks-different (steps open, customer, save and saved): Looks different in 4 areas.\n", body);
        Assert.Single(body.Split('\n'), s => s.Contains("looks-different", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("1.1.0", "1.1.0")]
    [InlineData(null, "1.1.0")]
    public void The_same_or_an_unknown_published_version_shows_the_new_one_alone(string? published, string expected)
    {
        var folder = Folder(Check.Replace("\"publishedVersion\": \"1.0.0\",", ""));
        var plan = PublishPlanner.Plan(Video(published), Assert.Single(PublishPlanner.ReadCheck(folder)), folder, environment: NoEnvironment);

        Assert.Equal(expected, plan.Request!.Notes.VersionText);
    }

    [Fact]
    public void Without_a_checked_version_the_registry_version_stays()
    {
        var folder = Folder(Check.Replace("\"appVersion\": \"1.1.0\",", ""));
        var plan = PublishPlanner.Plan(Video("1.0.0"), Assert.Single(PublishPlanner.ReadCheck(folder)), folder, environment: NoEnvironment);

        Assert.Equal(("1.0.0", null, "1.0.0"), (plan.Request!.Notes.AppVersion, plan.Request.Notes.PreviousAppVersion, plan.Request.Notes.VersionText));
    }
}
