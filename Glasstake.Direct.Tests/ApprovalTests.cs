using System.IO;
using System.Text.Json;
using Glasstake.Cli;
using Glasstake.Direct.Registry;
using Xunit;

namespace Glasstake.Direct.Tests;

/// <summary>
/// The approval state (B4) without a desktop: a made-up check result with re-shot versions goes into
/// glasstake.state.json; the auto rule, approve/reject, the release gate and the CLI's approve/reject/status.
/// </summary>
public class ApprovalTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "glasstake-approval-" + Guid.NewGuid().ToString("N")[..10]);

    private static readonly DateTime Now = new(2026, 12, 13, 10, 0, 0);

    private string Check => Path.Combine(_root, "check");

    private string StateFile => Path.Combine(_root, ApprovalFile.FileName);

    public ApprovalTests()
    {
        Program.WriteJobSummary = false;
        Directory.CreateDirectory(Check);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, true);
    }

    private VideoRegistry Registry(string approval = "always", bool block = false, double threshold = 3)
    {
        var file = Path.Combine(_root, VideoRegistry.FileName);
        File.WriteAllText(file, $$"""
            {
              "videos": [
                { "id": "export", "title": "Export", "shotList": "shotlists/export", "approval": "{{approval}}", "visualThreshold": {{threshold}}, "blockRelease": {{(block ? "true" : "false")}},
                  "publish": { "target": "docs-repo", "path": "docs/videos/export.mp4" } },
                { "id": "settings", "shotList": "shotlists/settings" },
                { "id": "broken", "shotList": "shotlists/broken" }
              ]
            }
            """);
        return VideoRegistry.Load(file);
    }

    /// <summary>
    /// visual.json of the export video with these step statuses and scores.
    /// </summary>
    private void Visual(params (string Status, double Score)[] steps)
    {
        Directory.CreateDirectory(Path.Combine(Check, "export"));
        var json = JsonSerializer.Serialize(new { threshold = 3, steps = steps.Select((s, i) => new { stepId = "s" + i, status = s.Status, score = s.Score }) });
        File.WriteAllText(Path.Combine(Check, "export", "visual.json"), json);
    }

    private static PrivacyCheck CleanPrivacy => new(true, 0, 0, []);

    private CheckResult Result(bool clean = true, PrivacyCheck? privacy = null, PendingGuide? guide = null, bool visual = true, string state = PendingVersion.Pending)
    {
        var reports = new Dictionary<string, string> { ["structure"] = "export/drift.html" };

        if (visual)
            reports["visual"] = "export/visual.json";

        var export = new VideoResult("export", "Export", VideoStatus.Changed,
            [new CheckReason("structure", VideoStatus.Changed, "moved", "Export moved by +510,0 px.", "export"), new CheckReason("structure", VideoStatus.Unchanged, "found", "same", "open")],
            reports, [], Reshoot: new PendingVersion(state, "take 1", "take 1 edit 1", @"C:\takes\take 1 edit 1", "export/export.mp4", clean, "4 of 4 edits carried over.",
                privacy ?? CleanPrivacy, guide ?? new PendingGuide("export/guide/guide.md", 4, 4, 2, 0)));

        return new CheckResult("glasstake.json", Now, [export, new VideoResult("settings", null, VideoStatus.Unchanged, [], new Dictionary<string, string>(), []),
            new VideoResult("broken", null, VideoStatus.Broken, [new CheckReason("structure", VideoStatus.Broken, "missing", "Refresh is gone.", "refresh")], new Dictionary<string, string>(), [])]);
    }

    private static readonly Func<string, string?> Ci = name => name switch
    {
        "GITHUB_SERVER_URL" => "https://github.com",
        "GITHUB_REPOSITORY" => "acme/app",
        "GITHUB_RUN_ID" => "42",
        _ => null
    };

    [Fact]
    public void Approval_a_re_shot_version_is_added_as_pending_with_how_to_review_it()
    {
        Visual(("changed", 12), ("unchanged", 0.5));
        var state = Approvals.Add(new ApprovalFile(), Registry(), Result(), Check, Now, Ci);

        var entry = Assert.Single(state.Videos);
        Assert.Equal("export", entry.Id);
        Assert.Equal(ApprovalState.Pending, entry.State);
        Assert.Equal(Path.GetFullPath(Check), entry.Check);
        Assert.Equal(Path.GetFullPath(Path.Combine(Check, "export", "export.mp4")), entry.Export);
        Assert.Equal(Path.GetFullPath(Path.Combine(Check, "export", "guide", "guide.md")), entry.Guide);
        Assert.Equal(["export moved: Export moved by +510,0 px."], entry.Changes);
        Assert.Equal(12, entry.VisualScore);
        Assert.Equal(3, entry.VisualThreshold);
        Assert.True(entry.PrivacyClean);
        Assert.Null(entry.Auto);
        Assert.Null(entry.Decision);
        Assert.Equal(@"Glasstake.Studio.exe review ""C:\takes\take 1 edit 1""", entry.Review.Studio);
        Assert.Equal("https://github.com/acme/app/actions/runs/42", entry.Review.Run);
        Assert.EndsWith("drift.html", entry.Review.Report);

        //Saved and read back the same (states in kebab case).
        state.Save(StateFile);
        Assert.Contains("\"state\": \"pending\"", File.ReadAllText(StateFile));
        Assert.Equal(ApprovalState.Pending, ApprovalFile.Load(StateFile)["EXPORT"]!.State);
        Assert.Empty(ApprovalFile.Load(Path.Combine(_root, "none.json")).Videos);
    }

    [Fact]
    public void Approval_failed_re_shoots_are_not_added_and_a_newer_version_replaces_the_old_entry()
    {
        Visual(("changed", 12));
        var registry = Registry();

        Assert.Empty(Approvals.Add(new ApprovalFile(), registry, Result(state: PendingVersion.Failed), Check, Now).Videos);

        var rejected = Approvals.Reject(Approvals.Add(new ApprovalFile(), registry, Result(), Check, Now), "export", "amir", Now, "caption cut off");
        Assert.Equal(ApprovalState.Rejected, rejected["export"]!.State);

        var next = Approvals.Add(rejected, registry, Result(), Check, Now.AddDays(1));
        Assert.Equal(ApprovalState.Pending, Assert.Single(next.Videos).State);
        Assert.Null(next["export"]!.Decision);
    }

    [Theory]
    [InlineData(2.9, true, true, true, true)]
    [InlineData(3.0, true, true, true, false)]
    [InlineData(12, true, true, true, false)]
    [InlineData(1, false, true, true, false)]
    [InlineData(1, true, false, true, false)]
    [InlineData(1, true, true, false, false)]
    public void Approval_auto_rule_needs_a_low_score_a_clean_re_shoot_and_clean_privacy(double score, bool clean, bool privacyClean, bool guideClean, bool approved)
    {
        Visual(("unchanged", 0), ("changed", score));
        var privacy = privacyClean ? CleanPrivacy : new PrivacyCheck(true, 1, 1, ["f1 email (high, a•••@x.com, 0–500 ms)"]);
        var guide = new PendingGuide("export/guide/guide.md", 4, 4, 2, 0, guideClean ? null : "1 finding could not be covered.");

        var entry = Approvals.Add(new ApprovalFile(), Registry("auto-below-threshold"), Result(clean, privacy, guide), Check, Now)["export"]!;

        Assert.Equal(approved ? ApprovalState.Approved : ApprovalState.Pending, entry.State);
        Assert.NotNull(entry.Auto);

        if (approved)
        {
            Assert.Equal(ApprovalDecision.Auto, entry.Decision!.By);
            Assert.Contains("below the threshold", entry.Auto);
        }
        else
        {
            Assert.Null(entry.Decision);
            Assert.StartsWith("needs a person", entry.Auto);
        }
    }

    [Fact]
    public void Approval_auto_rule_leaves_versions_whose_look_could_not_be_compared_to_a_person()
    {
        var registry = Registry("auto-below-threshold");

        Visual(("unchanged", 0), ("sizeChanged", 0));
        Assert.Contains("could not be compared", Approvals.Add(new ApprovalFile(), registry, Result(), Check, Now)["export"]!.Auto);

        Visual(("noBaseline", 0));
        Assert.Equal(ApprovalState.Pending, Approvals.Add(new ApprovalFile(), registry, Result(), Check, Now)["export"]!.State);

        //No visual check at all (a baseline without step frames).
        Assert.Contains("not compared", Approvals.Add(new ApprovalFile(), registry, Result(visual: false), Check, Now)["export"]!.Auto);

        //A video that always needs a person is never approved by the rule, however small the change.
        Visual(("changed", 0.1));
        Assert.Equal(ApprovalState.Pending, Approvals.Add(new ApprovalFile(), Registry("always"), Result(), Check, Now)["export"]!.State);
    }

    [Fact]
    public void Approval_approve_and_reject_follow_the_rules()
    {
        Visual(("changed", 12));
        var registry = Registry();
        var state = Approvals.Add(new ApprovalFile(), registry, Result(), Check, Now);

        Assert.Contains("No version of 'settings'", Assert.Throws<ApprovalException>(() => Approvals.Approve(state, "settings", "amir", Now)).Message);

        var approved = Approvals.Approve(state, "export", "amir", Now, "  looks right ");
        Assert.Equal(ApprovalState.Approved, approved["export"]!.State);
        Assert.Equal(new ApprovalDecision("amir", Now, "looks right"), approved["export"]!.Decision);
        Assert.Equal("approved by amir", approved["export"]!.Describe());

        //A rejected version can still be approved (a person changed their mind); a published one is final.
        var rejected = Approvals.Reject(approved, "export", "lena", Now, "wrong customer name");
        Assert.Equal("rejected by lena: wrong customer name", rejected["export"]!.Describe());
        Assert.Equal(ApprovalState.Approved, Approvals.Approve(rejected, "export", "amir", Now)["export"]!.State);

        var published = approved.With(Approvals.Published(approved["export"]!, "opened", Now, "https://github.com/acme/docs/pull/7", "glasstake/export"));
        Assert.Equal(ApprovalState.Published, published["export"]!.State);
        Assert.Throws<ApprovalException>(() => Approvals.Approve(published, "export", "amir", Now));
        Assert.Throws<ApprovalException>(() => Approvals.Reject(published, "export", "amir", Now));

        //Publishing the same version again keeps the pull request link when the target reports no new one.
        var again = Approvals.Published(published["export"]!, "unchanged", Now, null, null);
        Assert.Equal("https://github.com/acme/docs/pull/7", again.Publish!.PullRequest);
    }

    [Fact]
    public void Approval_a_version_with_private_data_needs_accept_privacy()
    {
        Visual(("changed", 12));
        var privacy = new PrivacyCheck(true, 1, 1, ["f1 email (high, a•••@x.com, 0–500 ms)"]);
        var state = Approvals.Add(new ApprovalFile(), Registry(), Result(privacy: privacy), Check, Now);

        var error = Assert.Throws<ApprovalException>(() => Approvals.Approve(state, "export", "amir", Now));
        Assert.Contains("--accept-privacy", error.Message);
        Assert.DoesNotContain("a@x.com", error.Message);

        var accepted = Approvals.Approve(state, "export", "amir", Now, acceptPrivacy: true);
        Assert.True(accepted["export"]!.Decision!.AcceptPrivacy);
    }

    [Fact]
    public void Approval_a_proposed_pending_version_stays_pending()
    {
        Visual(("changed", 12));
        var state = Approvals.Add(new ApprovalFile(), Registry(), Result(), Check, Now);
        var proposed = Approvals.Published(state["export"]!, "opened", Now, "https://github.com/acme/docs/pull/8", "glasstake/export");

        Assert.Equal(ApprovalState.Pending, proposed.State);
        Assert.True(proposed.Publish!.Proposal);
        Assert.Contains("proposed in https://github.com/acme/docs/pull/8", proposed.Describe());
    }

    [Fact]
    public void Approval_release_gate_blocks_only_for_block_release_videos_that_need_a_person()
    {
        Visual(("changed", 12));
        Result().Save(Check);

        var registry = Registry(block: true);
        var state = Approvals.Add(new ApprovalFile(), registry, Result(), Check, Now);

        var items = Approvals.Release(registry, state, Check);
        Assert.Equal(["export", "settings", "broken"], items.Select(s => s.Id));
        Assert.True(items[0].Blocks);
        Assert.False(items[1].NeedsPerson);
        Assert.True(items[2].NeedsPerson);
        Assert.False(items[2].Blocks);
        Assert.Equal(Approvals.BlocksRelease, Approvals.ExitCode(items));

        var approved = Approvals.Release(registry, Approvals.Approve(state, "export", "amir", Now), Check);
        Assert.False(approved[0].NeedsPerson);
        Assert.Equal(2, Approvals.ExitCode(approved));

        //Without blockRelease a waiting video is reported, never blocking.
        var open = Approvals.Release(Registry(block: false), state, Check);
        Assert.Equal(2, Approvals.ExitCode(open));

        var markdown = Approvals.ToMarkdown(items);
        Assert.Contains("the release waits", markdown);
        Assert.Contains("12 % (threshold 3 %)", markdown);
        Assert.Contains("glasstake approve <video>", markdown);
        Assert.Contains("`export`", markdown);

        //All unchanged and nothing waiting: 0.
        var calm = new CheckResult("glasstake.json", Now, [new VideoResult("export", null, VideoStatus.Unchanged, [], new Dictionary<string, string>(), [])]);
        calm.Save(Check);
        Assert.Equal(0, Approvals.ExitCode(Approvals.Release(Registry(block: true), new ApprovalFile(), Check)));
    }

    [Fact]
    public void Approval_state_file_errors_are_clear()
    {
        File.WriteAllText(StateFile, "{ not json");
        Assert.Contains("not a valid approval state", Assert.Throws<ApprovalException>(() => ApprovalFile.Load(StateFile)).Message);

        File.WriteAllText(StateFile, """{ "version": 9, "videos": [] }""");
        Assert.Contains("version 9", Assert.Throws<ApprovalException>(() => ApprovalFile.Load(StateFile)).Message);
    }

    [Fact]
    public void Approval_current_user_comes_from_the_environment()
    {
        Assert.Equal("lena", Approvals.CurrentUser(name => name == "GLASSTAKE_APPROVER" ? "lena" : name == "GITHUB_ACTOR" ? "bot" : null));
        Assert.Equal("octo", Approvals.CurrentUser(name => name == "GITHUB_ACTOR" ? "octo" : null));
    }

    [Fact]
    public async Task Approval_cli_approve_reject_and_status()
    {
        Visual(("changed", 12));
        var registry = Registry(block: true);
        Result().Save(Check);
        Approvals.Add(new ApprovalFile(), registry, Result(), Check, Now).Save(StateFile);

        Assert.Equal(Program.Ok, await Program.RunAsync(["approve", "--help"]));

        //Status: the blocking video waits → 3.
        Assert.Equal(Approvals.BlocksRelease, await Program.RunAsync(["status", _root, "--check", Check]));

        Assert.Equal(Program.Ok, await Program.RunAsync(["reject", "export", "--registry", _root, "--note", "wrong data", "--by", "lena"]));
        Assert.Equal("lena", ApprovalFile.Load(StateFile)["export"]!.Decision!.By);

        Assert.Equal(Program.Ok, await Program.RunAsync(["approve", "export", "--registry", _root, "--by", "amir"]));
        var entry = ApprovalFile.Load(StateFile)["export"]!;
        Assert.Equal(ApprovalState.Approved, entry.State);
        Assert.Equal("amir", entry.Decision!.By);

        //Only the broken video still needs a person; it does not block.
        Assert.Equal(Program.NeedsReview, await Program.RunAsync(["status", _root, "--check", Check]));

        //Another state file.
        var other = Path.Combine(_root, "ci", "state.json");
        Approvals.Add(new ApprovalFile(), registry, Result(), Check, Now).Save(other);
        Assert.Equal(Program.Ok, await Program.RunAsync(["approve", "export", "--registry", _root, "--state", other]));
        Assert.Equal(ApprovalState.Approved, ApprovalFile.Load(other)["export"]!.State);

        //Errors: no such video, nothing pending, missing id, bad options.
        Assert.Equal(Program.Error, await Program.RunAsync(["approve", "nope", "--registry", _root]));
        Assert.Equal(Program.Error, await Program.RunAsync(["approve", "settings", "--registry", _root]));
        Assert.Equal(Program.Error, await Program.RunAsync(["approve", "--registry", _root]));
        Assert.Equal(Program.Error, await Program.RunAsync(["reject", "export", "--registry", _root, "--accept-privacy"]));
        Assert.Equal(Program.Error, await Program.RunAsync(["status", _root, "--note", "x"]));
        Assert.Equal(Program.Error, await Program.RunAsync(["approve", "export", "--registry", _root, "--state"]));
    }

    [Fact]
    public void Approval_cli_options_parse()
    {
        var approve = ApprovalOptions.Parse("approve", ["export", "settings", "--note", "ok", "--by", "amir", "--accept-privacy", "--state", "s.json", "--registry", "r"]);
        Assert.Equal(["export", "settings"], approve.Videos);
        Assert.Equal(("ok", "amir", true, "s.json", "r"), (approve.Note, approve.By, approve.AcceptPrivacy, approve.State, approve.Registry));

        var status = ApprovalOptions.Parse("status", ["reg", "--check", "c"]);
        Assert.Equal(("reg", "c"), (status.Registry, status.Check));
        Assert.Throws<ArgumentException>(() => ApprovalOptions.Parse("status", ["a", "b"]));
        Assert.Throws<ArgumentException>(() => ApprovalOptions.Parse("approve", ["x", "--check", "c"]));
        Assert.Throws<ArgumentException>(() => ApprovalOptions.Parse("reject", ["x", "--bogus", "c"]));
    }

    [Fact]
    public async Task Approval_check_and_drift_refuse_a_misplaced_state_option()
    {
        Registry();

        //--state belongs to check --reshoot (and the approval commands).
        Assert.Equal(Program.Error, Program.Main(["check", _root, "--state", StateFile]));
        Assert.Equal(Program.Error, Program.Main(["drift", _root, "--state", StateFile]));
        Assert.Equal(Program.Error, await PublishCommand.RunAsync([_root, "--pending", "sometimes"]));
    }
}
