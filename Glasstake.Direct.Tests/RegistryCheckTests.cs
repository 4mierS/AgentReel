using System.IO;
using System.Text.Json;
using Glasstake.Cli;
using Glasstake.Direct.Registry;
using Glasstake.Editing.Privacy;
using Box = Glasstake.Direct.Box;
using Xunit;

namespace Glasstake.Direct.Tests;

/// <summary>
/// glasstake check without a desktop: drift reports are made up, so classification, isolation of failing videos and the
/// summaries are checked as pure logic.
/// </summary>
public class RegistryCheckTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "glasstake-check-" + Guid.NewGuid().ToString("N"));

    public RegistryCheckTests() => Program.WriteJobSummary = false;

    public void Dispose()
    {
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, true);
    }

    private static readonly ElementSnapshot Snapshot = new("ExportButton", "Export", "Button", null, ["Window"], new Box(10, 10, 80, 24), "Invoices", "baseline/export.png");

    private static ElementInfo Element(int x = 10, string name = "Export") => new("ExportButton", name, "Button", null, ["Window"], new Box(x, 10, 80, 24), "Invoices");

    private static DriftItem Item(string id, Drift? drift, StepStatus status = StepStatus.Done, bool baseline = true, string note = "Unchanged.") =>
        new(id, ShotAction.Click, null, drift, status, baseline ? Snapshot : null, status == StepStatus.Done ? Element() : null, null, null, note);

    private static DriftReport Report(params DriftItem[] items) => new("demo", DateTime.Now, items);

    private static ShotList List(string name, bool baseline = true) => new()
    {
        Name = name,
        App = new AppTarget("App.exe"),
        Steps =
        [
            new ShotStep("open", ShotAction.Launch),
            new ShotStep("export", ShotAction.Click, new Locator("ExportButton", ControlType: "Button", Snapshot: baseline ? Snapshot : null))
        ]
    };

    /// <summary>
    /// A list whose steps a, b, d have a baseline and c is new (a target without a snapshot).
    /// </summary>
    private static readonly ShotList Steps = new()
    {
        Name = "demo",
        App = new AppTarget("App.exe"),
        Steps =
        [
            new ShotStep("open", ShotAction.Launch),
            new ShotStep("export", ShotAction.Click, new Locator("ExportButton", Snapshot: Snapshot)),
            new ShotStep("a", ShotAction.Click, new Locator("A", Snapshot: Snapshot)),
            new ShotStep("b", ShotAction.Click, new Locator("B", Snapshot: Snapshot)),
            new ShotStep("c", ShotAction.Click, new Locator("C")),
            new ShotStep("d", ShotAction.Click, new Locator("D", Snapshot: Snapshot))
        ]
    };

    [Fact]
    public void Drift_maps_to_unchanged_changed_or_broken()
    {
        var unchanged = StructuralCheck.Reasons(Report(Item("open", null, baseline: false), Item("export", Drift.Unchanged)), Steps);
        Assert.Empty(unchanged);
        Assert.Equal(VideoStatus.Unchanged, CheckResult.Classify(unchanged));

        var changed = StructuralCheck.Reasons(Report(Item("a", Drift.Moved, note: "moved by +40,0 px."), Item("b", Drift.Changed), Item("c", null, baseline: false)), Steps);
        Assert.Equal(["moved", "changed", "no-baseline"], changed.Select(s => s.Kind));
        Assert.All(changed, a => Assert.Equal((VideoStatus.Changed, StructuralCheck.Name), (a.Effect, a.Source)));
        Assert.Equal(("a", "moved by +40,0 px."), (changed[0].StepId, changed[0].Note));
        Assert.Equal(VideoStatus.Changed, CheckResult.Classify(changed));

        var broken = StructuralCheck.Reasons(Report(Item("a", Drift.Moved), Item("b", Drift.Missing, StepStatus.Failed), Item("c", null, StepStatus.Failed), Item("d", null, StepStatus.Skipped)), Steps);
        Assert.Equal(["moved", "missing", "failed", "not-played"], broken.Select(s => s.Kind));
        Assert.Equal(VideoStatus.Broken, CheckResult.Classify(broken));
    }

    /// <summary>
    /// Stands in for visual drift (B2): the classification takes every check's reasons together.
    /// </summary>
    private sealed class FakeCheck(string source, Func<VideoCheckContext, VideoCheckOutcome> check) : IVideoCheck
    {
        public string Source => source;

        public Task<VideoCheckOutcome> CheckAsync(VideoCheckContext context, CancellationToken token = default) => Task.FromResult(check(context));
    }

    private VideoRegistry Registry(string json, params ShotList[] lists)
    {
        Directory.CreateDirectory(_folder);

        foreach (var list in lists)
            list.Save(Path.Combine(_folder, "lists", list.Name));

        var file = Path.Combine(_folder, VideoRegistry.FileName);
        File.WriteAllText(file, json);
        return VideoRegistry.Load(file);
    }

    [Fact]
    public async Task A_video_that_cannot_be_checked_does_not_stop_the_others()
    {
        var registry = Registry("""
            {
              "videos": [
                { "id": "same", "title": "Same | as before", "shotList": "lists/same" },
                { "id": "moved", "shotList": "lists/moved", "blockRelease": true },
                { "id": "gone", "shotList": "lists/gone" },
                { "id": "crash", "shotList": "lists/crash" },
                { "id": "new", "shotList": "lists/new" },
                { "id": "nobase", "shotList": "lists/same", "baseline": "missing/baseline" },
                { "id": "icon", "shotList": "lists/same" }
              ]
            }
            """, List("same"), List("moved"), List("crash"), List("new", baseline: false));

        var played = new List<string>();

        var structure = new StructuralCheck((list, folder, output, token) =>
        {
            played.Add(list.Name);
            File.WriteAllText(Path.Combine(output, DriftReport.HtmlFile), "<html>");

            return Task.FromResult(list.Name switch
            {
                "moved" => Report(Item("open", null, baseline: false), Item("export", Drift.Moved, note: "moved by +40,0 px.")),
                "crash" => throw new InvalidOperationException("The app did not start."),
                _ => Report(Item("open", null, baseline: false), Item("export", Drift.Unchanged))
            });
        });

        var visual = new FakeCheck("visual", context => context.Video.Id == "icon"
            ? new VideoCheckOutcome([new CheckReason("visual", VideoStatus.Changed, "pixels", "12 % of the frame changed.", "export")], Warning: "Someone moved the mouse.")
            : new VideoCheckOutcome([]));

        var started = new List<string>();
        var output = Path.Combine(_folder, "out");
        var result = await new RegistryCheck([structure, visual]) { Starting = video => started.Add(video.Id) }.RunAsync(registry, output);

        Assert.Equal(["same", "moved", "gone", "crash", "new", "nobase", "icon"], started);
        Assert.Equal(["same", "moved", "crash", "same"], played);

        var status = result.Videos.ToDictionary(k => k.Id, v => v.Status);
        Assert.Equal(VideoStatus.Unchanged, status["same"]);
        Assert.Equal(VideoStatus.Changed, status["moved"]);
        Assert.Equal(VideoStatus.Broken, status["gone"]);
        Assert.Equal(VideoStatus.Broken, status["crash"]);
        Assert.Equal(VideoStatus.Broken, status["new"]);
        Assert.Equal(VideoStatus.Broken, status["nobase"]);
        Assert.Equal(VideoStatus.Changed, status["icon"]);

        var gone = result.Videos.Single(s => s.Id == "gone").Reasons.Single();
        Assert.Equal(("registry", "shot-list"), (gone.Source, gone.Kind));
        Assert.Contains("lists/gone", gone.Note);

        var crash = result.Videos.Single(s => s.Id == "crash").Reasons.Single();
        Assert.Equal((StructuralCheck.Name, "error", "The check could not run: The app did not start."), (crash.Source, crash.Kind, crash.Note));

        Assert.Equal("no-baseline", result.Videos.Single(s => s.Id == "new").Reasons.Single().Kind);
        Assert.Contains("missing/baseline", result.Videos.Single(s => s.Id == "nobase").Reasons.Single().Note);

        Assert.Equal("moved/drift.html", result.Videos.Single(s => s.Id == "moved").Reports[StructuralCheck.Name]);
        Assert.Equal(["Someone moved the mouse."], result.Videos.Single(s => s.Id == "icon").Warnings);
        Assert.True(result.Videos.Single(s => s.Id == "moved").BlocksRelease);

        Assert.Equal(["moved", "icon"], result.ToReshoot);
        Assert.True(result.NeedsPerson);
        Assert.True(result.BlocksRelease);
        Assert.Equal(Program.NeedsReview, result.ExitCode);
        Assert.Equal("7 videos: 1 unchanged, 2 changed, 4 broken.", result.Summary);
    }

    [Fact]
    public async Task All_unchanged_is_exit_code_0_and_only_picks_videos()
    {
        var registry = Registry("""{ "videos": [ { "id": "a", "shotList": "lists/a" }, { "id": "b", "shotList": "lists/b" } ] }""", List("a"), List("b"));
        var check = new RegistryCheck([new StructuralCheck((list, folder, output, token) => Task.FromResult(Report(Item("export", Drift.Unchanged))))]);

        var all = await check.RunAsync(registry, Path.Combine(_folder, "out"));
        Assert.Equal((Program.Ok, false, 0), (all.ExitCode, all.NeedsPerson, all.ToReshoot.Count));

        var one = await check.RunAsync(registry, Path.Combine(_folder, "out"), ["B"]);
        Assert.Equal("b", Assert.Single(one.Videos).Id);

        await Assert.ThrowsAsync<ArgumentException>(() => check.RunAsync(registry, Path.Combine(_folder, "out"), ["c"]));
    }

    [Fact]
    public async Task The_app_from_the_registry_and_the_command_line_reaches_the_player()
    {
        var registry = Registry("""{ "app": { "path": "build/App.exe", "arguments": "--v1" }, "videos": [ { "id": "a", "shotList": "lists/a" } ] }""", List("a"));
        AppTarget? app = null;

        var check = new RegistryCheck([new StructuralCheck((list, folder, output, token) =>
        {
            app = list.App;
            return Task.FromResult(Report(Item("export", Drift.Unchanged)));
        })])
        {
            Prepare = Options.Parse(["--args", "--v2"]).Apply
        };

        await check.RunAsync(registry, Path.Combine(_folder, "out"));

        Assert.Equal((Path.Combine(_folder, "build", "App.exe"), "--v2"), (app!.Path, app.Arguments));
    }

    private static CheckResult Sample() => new("glasstake.json", new DateTime(2026, 12, 13), [
        new VideoResult("same", "Same | as before", VideoStatus.Unchanged, [], new Dictionary<string, string>(), []),
        new VideoResult("moved", null, VideoStatus.Changed,
            [.. Enumerable.Range(1, 7).Select(s => new CheckReason("structure", VideoStatus.Changed, "moved", $"moved by +{s},0 px.", $"step{s}"))],
            new Dictionary<string, string> { ["structure"] = "moved/drift.html" }, [], BlockRelease: true,
            Reshoot: new PendingVersion(PendingVersion.Pending, "take 1", "take 1 edit 1", @"C:\Recordings\take 1 edit 1", "moved/moved.mp4", true, "All placed.",
                new PrivacyCheck(true, 2, 1, ["p1 email (medium, a***@example.com, 1200–3400 ms)", "p2 IP address (low, 10.*.*.*, 0–500 ms)"]))),
        new VideoResult("icon", null, VideoStatus.Changed, [new CheckReason("visual", VideoStatus.Changed, "pixels", "New icon.", "export")],
            new Dictionary<string, string>(), [],
            Reshoot: new PendingVersion(PendingVersion.Pending, "take 2", "take 2 edit 1", null, "icon/icon.mp4", true, "All placed.", new PrivacyCheck(true, 0, 0, []))),
        new VideoResult("ocr", null, VideoStatus.Changed, [new CheckReason("visual", VideoStatus.Changed, "pixels", "New icon.", "export")],
            new Dictionary<string, string>(), [],
            Reshoot: new PendingVersion(PendingVersion.Pending, "take 3", "take 3 edit 1", null, "ocr/ocr.mp4", true, "All placed.", new PrivacyCheck(false, 0, 0, [], "No OCR language installed."))),
        new VideoResult("gone", "Gone", VideoStatus.Broken,
            [new CheckReason("structure", VideoStatus.Broken, "missing", "Not found:\nno Refresh button.", "refresh")],
            new Dictionary<string, string>(), ["Someone typed | during the run."])
    ]);

    [Fact]
    public void The_summary_lists_each_video_what_to_reshoot_and_what_waits_for_approval()
    {
        var md = Sample().ToMarkdown();

        Assert.StartsWith("### Glasstake check\n\n5 videos: 1 unchanged, 3 changed, 1 broken.", md);
        Assert.Contains("**A video that blocks the release needs a person.**", md);
        Assert.Contains("| Same \\| as before (`same`) | ✅ unchanged | – |", md);
        Assert.Contains("| `moved` | 🔄 changed (blocks release) | `step1` moved: moved by +1,0 px.<br>", md);
        Assert.Contains("<br>… and 2 more |", md);
        Assert.DoesNotContain("step6", md);
        Assert.Contains("| Gone (`gone`) | ❌ broken | `refresh` missing: Not found: no Refresh button. |", md);
        Assert.Contains("**To re-shoot:** `moved`, `icon`, `ocr`", md);
        Assert.Contains("**Needs a fixed shot list:** `gone`", md);
        Assert.Contains("#### Re-shot, pending approval", md);
        Assert.Contains("| `moved` | `take 1 edit 1` | All steps played, all edits placed. | ⚠ 1 private finding(s): p1 email (medium, a***@example.com, 1200–3400 ms); p2 IP address (low, 10.*.*.*, 0–500 ms). Redact before approving. |", md);
        Assert.Contains("| `icon` | `take 2 edit 1` | All steps played, all edits placed. | ✅ No private data found. |", md);
        Assert.Contains("| `ocr` | `take 3 edit 1` | All steps played, all edits placed. | ⚠ Not scanned for private data (No OCR language installed.): check the video before approving. |", md);
        Assert.Contains("**Private data may be visible in `moved`, `ocr`:**", md);
        Assert.Contains("> ⚠ `gone`: Someone typed \\| during the run.", md);
    }

    [Fact]
    public void Check_json_is_camel_case_with_statuses_as_words()
    {
        var result = Sample();
        result.Save(_folder);

        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(_folder, CheckResult.JsonFile)));
        var root = json.RootElement;

        Assert.Equal(["changed"], root.GetProperty("videos").EnumerateArray().Where(w => w.GetProperty("id").GetString() == "moved").Select(s => s.GetProperty("status").GetString()));
        Assert.Equal("moved", root.GetProperty("toReshoot")[0].GetString());
        Assert.True(root.GetProperty("needsPerson").GetBoolean());
        Assert.Equal(2, root.GetProperty("exitCode").GetInt32());
        var reshoot = root.GetProperty("videos")[1].GetProperty("reshoot");
        Assert.Equal("pending-approval", reshoot.GetProperty("state").GetString());
        Assert.Equal((2, 1, false), (reshoot.GetProperty("privacy").GetProperty("findings").GetInt32(), reshoot.GetProperty("privacy").GetProperty("open").GetInt32(), reshoot.GetProperty("privacy").GetProperty("clean").GetBoolean()));
        Assert.Equal("broken", root.GetProperty("videos")[4].GetProperty("reasons")[0].GetProperty("effect").GetString());
        Assert.Equal(result.ToMarkdown(), File.ReadAllText(Path.Combine(_folder, CheckResult.MarkdownFile)));

        var back = JsonSerializer.Deserialize<CheckResult>(File.ReadAllText(Path.Combine(_folder, CheckResult.JsonFile)), CheckResult.Json)!;
        Assert.Equal(result.Videos.Select(s => (s.Id, s.Status)), back.Videos.Select(s => (s.Id, s.Status)));
    }

    [Fact]
    public async Task The_cli_checks_a_registry_and_writes_check_json_and_md()
    {
        //Without a baseline nothing is played, so this runs without a desktop.
        var registry = Registry("""{ "videos": [ { "id": "new", "shotList": "lists/new" } ] }""", List("new", baseline: false));
        var output = Path.Combine(_folder, "out");

        Assert.Equal(Program.NeedsReview, await Program.RunAsync(["check", registry.File, "--out", output, "--video", "new"]));

        var md = File.ReadAllText(Path.Combine(output, CheckResult.MarkdownFile));
        Assert.Contains("| `new` | ❌ broken | no-baseline:", md);
        Assert.True(File.Exists(Path.Combine(output, CheckResult.JsonFile)));

        await Assert.ThrowsAsync<FileNotFoundException>(() => Program.RunAsync(["check", Path.Combine(_folder, "lists")]));
        await Assert.ThrowsAsync<ArgumentException>(() => Program.RunAsync(["check", registry.File, "--export", "a.mp4"]));
        await Assert.ThrowsAsync<ArgumentException>(() => Program.RunAsync(["drift", Path.Combine(_folder, "lists", "new"), "--reshoot"]));

        File.WriteAllText(registry.File, """{ "videos": [ { "id": "x" } ] }""");
        var error = await Assert.ThrowsAsync<RegistryException>(() => Program.RunAsync(["check", registry.File]));
        Assert.Contains("shotList: required", error.Message);
    }

    [Fact]
    public void Privacy_findings_are_listed_masked_and_only_medium_and_high_count_as_open()
    {
        PrivacyFinding Finding(string id, PrivacyKind kind, PrivacySeverity severity, string masked) =>
            new(id, kind, severity, masked, 100, 900, new Editing.Privacy.Box(1, 2, 3, 4), []);

        var privacy = Program.Privacy([
            Finding("p1", PrivacyKind.Phone, PrivacySeverity.Low, "+49 *** 12"),
            Finding("p2", PrivacyKind.ApiKey, PrivacySeverity.High, "sk-***9f"),
            Finding("p3", PrivacyKind.Email, PrivacySeverity.Medium, "a***@example.com")
        ]);

        Assert.Equal((true, 3, 2, false), (privacy.Scanned, privacy.Findings, privacy.Open, privacy.Clean));
        Assert.Equal("p2 API key (high, sk-***9f, 100–900 ms)", privacy.Items[0]);
        Assert.StartsWith("2 private finding(s): p2 API key", privacy.Describe());

        var low = Program.Privacy([Finding("p1", PrivacyKind.Phone, PrivacySeverity.Low, "+49 *** 12")]);
        Assert.True(low.Clean);
        Assert.Equal("No private data found (1 low finding(s) only).", low.Describe());
        Assert.True(Program.Privacy([]).Clean);
        Assert.False(new PrivacyCheck(false, 0, 0, [], "OCR failed.").Clean);
    }

    [Fact]
    public void Check_options_parse()
    {
        var options = Options.Parse(["--reshoot", "--video", "a", "--video", "b", "--out", "x"]);

        Assert.True(options.Reshoot);
        Assert.Equal(["a", "b"], options.Videos);
        Assert.Equal("x", options.Out);
        Assert.False(Options.Parse([]).Reshoot);
    }
}
