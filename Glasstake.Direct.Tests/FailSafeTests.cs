using System.IO;
using Glasstake.Cli;
using Glasstake.Core;
using Glasstake.Direct.Visual;
using Glasstake.Editing.Guides;
using Glasstake.Editing.Shots;
using Xunit;
using Box = Glasstake.Direct.Box;

namespace Glasstake.Direct.Tests;

/// <summary>
/// F1 without a desktop: a take that stopped at a failed step is marked failed (shots.json), is not the "previous" take
/// of a re-shoot, gives no guide unless forced (CLI exit 2), and a baseline says which steps got a snapshot. Takes are
/// synthetic (frames from <see cref="Picture"/>, PNG encoding needs WPF but no desktop).
/// </summary>
public sealed class FailSafeTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "glasstake-failsafe-" + Guid.NewGuid().ToString("N"));

    public FailSafeTests()
    {
        Program.WriteJobSummary = false;
        Directory.CreateDirectory(_folder);
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, true);
    }

    private static ShotList List(string name) => new()
    {
        Name = name,
        App = new AppTarget("App.exe"),
        Steps =
        [
            new ShotStep("open", ShotAction.Launch),
            new ShotStep("name", ShotAction.Type, new Locator("NameBox", ControlType: "Edit"), "Report"),
            new ShotStep("ok", ShotAction.Click, new Locator("OkButton", ControlType: "Button")),
            new ShotStep("wait", ShotAction.Pause, Ms: 200)
        ]
    };

    /// <summary>
    /// The F3 situation: "name" failed, so filming stopped and "ok" and "wait" were never played.
    /// </summary>
    private static List<TakeStep> StoppedSteps() =>
    [
        new TakeStep("open", ShotAction.Launch, StepStatus.Done, 0, 500),
        new TakeStep("name", ShotAction.Type, StepStatus.Failed, 500, 900, Error: "Edit #NameBox was not found."),
        new TakeStep("ok", ShotAction.Click, StepStatus.Skipped, 900, 900, Error: "not played: step \"name\" failed before it"),
        new TakeStep("wait", ShotAction.Pause, StepStatus.Skipped, 900, 900, Error: "not played: step \"name\" failed before it")
    ];

    private static List<TakeStep> GoodSteps() =>
    [
        new TakeStep("open", ShotAction.Launch, StepStatus.Done, 0, 500),
        new TakeStep("name", ShotAction.Type, StepStatus.Done, 500, 900, new Box(10, 10, 60, 16)),
        new TakeStep("ok", ShotAction.Click, StepStatus.Done, 900, 1300, new Box(80, 10, 30, 16)),
        new TakeStep("wait", ShotAction.Pause, StepStatus.Done, 1300, 1500)
    ];

    private static ShotTake Take(string list, List<TakeStep> steps) => new(list, DateTime.Now, new Box(0, 0, 120, 60), steps, ShotTake.FailureOf(steps));

    /// <summary>
    /// A recording with <paramref name="take"/> as its shots.json, in the current recording store.
    /// </summary>
    private static Recording Film(ShotTake take, DateTime created)
    {
        var recording = new Recording(Path.Combine(RecordingStore.Root, $"{take.ShotList} {created:HH-mm-ss-fff}")) { Created = created, Width = 120, Height = 60 };
        Directory.CreateDirectory(recording.Folder);

        for (var i = 0; i < 4; i++)
        {
            var path = Path.Combine(recording.Folder, $"{i}.png");
            Picture.Filled(120, 60, (byte)(40 * i), 120, 200).Save(path);
            recording.Frames.Add(new RecordedFrame(path, 500) { Index = i });
        }

        recording.Save();
        take.Save(recording.Folder);
        return recording;
    }

    [Fact]
    public void A_take_that_stopped_names_the_failed_step_and_counts_what_was_not_played()
    {
        var failure = ShotTake.FailureOf(StoppedSteps());

        Assert.Equal("Filming stopped at step \"name\" (type): Edit #NameBox was not found. 2 later steps were not played.", failure);
        Assert.Null(ShotTake.FailureOf(GoodSteps()));
        Assert.Equal("Filming stopped at step \"name\" (type): it timed out. 2 later steps were not played.",
            ShotTake.FailureOf(StoppedSteps().Select(s => s.StepId == "name" ? s with { Error = "it timed out" } : s).ToList()));

        var take = Take("list", StoppedSteps());
        Assert.True(take.Failed);
        Assert.Equal(["name", "ok", "wait"], take.FailedSteps.Select(s => s.StepId));
        Assert.Equal("step \"name\" failed: Edit #NameBox was not found.", take.DescribeFailures()[0]);
        Assert.Equal("step \"ok\" was not played (not played: step \"name\" failed before it)", take.DescribeFailures()[1]);

        Assert.False(Take("list", GoodSteps()).Failed);

        //A take filmed before F1 (it played on after a failure, no Failure saved) is no good take either.
        Assert.True((take with { Failure = null }).Failed);
    }

    [Fact]
    public void The_failure_is_saved_in_shots_json()
    {
        var take = Take("list", StoppedSteps());
        take.Save(_folder);

        var json = File.ReadAllText(Path.Combine(_folder, ShotTake.FileName));
        Assert.Contains("\"failure\": \"Filming stopped at step", json.Replace("\":\"", "\": \""));
        Assert.DoesNotContain("failedSteps", json);

        var loaded = ShotTake.Load(_folder)!;
        Assert.Equal(take.Failure, loaded.Failure);
        Assert.True(loaded.Failed);

        //Older shots.json files have no failure: still read.
        File.WriteAllText(Path.Combine(_folder, ShotTake.FileName), json.Replace("\"failure\"", "\"unused\""));
        Assert.Null(ShotTake.Load(_folder)!.Failure);
    }

    [Fact]
    public void A_failed_take_is_never_the_previous_good_take()
    {
        using var store = RecordingStore.Use(Path.Combine(_folder, "recordings"));
        var name = "latest-" + Guid.NewGuid().ToString("N")[..8];

        var good = Film(Take(name, GoodSteps()), DateTime.Now.AddMinutes(-2));
        var failed = Film(Take(name, StoppedSteps()), DateTime.Now.AddMinutes(-1));

        Assert.Equal(failed.Folder, Takes.Latest(name)!.Value.Recording.Folder);
        Assert.Equal(good.Folder, Takes.Latest(name, good: true)!.Value.Recording.Folder);
    }

    [Fact]
    public async Task The_guide_of_a_failed_take_is_refused_with_exit_code_2_unless_forced()
    {
        using var store = RecordingStore.Use(Path.Combine(_folder, "recordings"));
        var name = "guide-" + Guid.NewGuid().ToString("N")[..8];
        var folder = Path.Combine(_folder, "list");
        var output = Path.Combine(_folder, "guide");
        List(name).Save(folder);
        Film(Take(name, StoppedSteps()), DateTime.Now);

        var refused = await Assert.ThrowsAsync<FailedTakeException>(() => Program.RunAsync(["guide", folder, "--out", output]));
        Assert.Contains("step \"name\" failed: Edit #NameBox was not found.", refused.Message);
        Assert.Equal(Program.NeedsReview, Program.Main(["guide", folder, "--out", output]));
        Assert.False(File.Exists(Path.Combine(output, Guide.FileName)));

        //Forced: written, and it says so on the page. Exit 0, or 2 when the screenshots could not be scanned here.
        var forced = Program.Main(["guide", folder, "--out", output, "--allow-failed"]);
        Assert.NotEqual(Program.Error, forced);

        var markdown = File.ReadAllText(Path.Combine(output, Guide.FileName));
        Assert.Contains("> **Warning: this guide is incomplete.**", markdown);
        Assert.Contains(Guide.FailedTakeMarker + "name, ok, wait -->", markdown);
        Assert.Equal(["name", "ok", "wait"], Glasstake.Publish.PublishPlanner.FailedSteps(markdown));
    }

    [Fact]
    public async Task Allow_failed_belongs_to_guide_only()
    {
        var folder = Path.Combine(_folder, "list");
        List("options-" + Guid.NewGuid().ToString("N")[..8]).Save(folder);

        Assert.True(Options.Parse(["--allow-failed"]).AllowFailed);
        Assert.False(Options.Parse([]).AllowFailed);

        foreach (var command in new[] { "film", "reshoot", "baseline", "drift" })
        {
            var refused = await Assert.ThrowsAsync<ArgumentException>(() => Program.RunAsync([command, folder, "--allow-failed"]));
            Assert.Contains("--allow-failed", refused.Message);
        }

        Assert.True(PublishOptions.Parse(["--allow-failed"]).AllowFailed);
    }

    private static readonly ElementInfo Element = new("NameBox", null, "Edit", null, ["Window"], new Box(10, 10, 60, 16), "App");

    private static ShotRun Run(params StepResult[] steps) => new("list", DateTime.Now, 1, steps);

    [Fact]
    public void A_baseline_where_no_step_got_a_snapshot_is_no_baseline()
    {
        //F5: only the launch played; "name" failed and the run stopped.
        var run = Run(
            new StepResult("open", ShotAction.Launch, StepStatus.Done, 0, 100),
            new StepResult("name", ShotAction.Type, StepStatus.Failed, 100, 200, Error: "Edit #NameBox was not found."),
            new StepResult("ok", ShotAction.Click, StepStatus.Skipped, 200, 200, Error: "not played: step \"name\" failed before it"),
            new StepResult("wait", ShotAction.Pause, StepStatus.Skipped, 200, 200));

        var coverage = BaselineCoverage.Of(List("list"), run);

        Assert.True(coverage.None);
        Assert.Empty(coverage.Recorded);
        Assert.Equal(["name", "ok"], coverage.Missing.Select(s => s.StepId));
        Assert.Equal(["open", "wait"], coverage.WithoutElement);
        Assert.StartsWith("No baseline recorded: none of the 2 steps with an element played.", coverage.Describe());
        Assert.Contains("no snapshot: name – it failed: Edit #NameBox was not found.", coverage.Describe());
        Assert.DoesNotContain("Baseline saved", coverage.Describe());
        Assert.Equal(Program.Error, Program.BaselineExitCode(run, coverage));
    }

    [Fact]
    public void A_baseline_reports_which_steps_got_a_snapshot()
    {
        var partial = Run(
            new StepResult("open", ShotAction.Launch, StepStatus.Done, 0, 100),
            new StepResult("name", ShotAction.Type, StepStatus.Done, 100, 200, Element: Element),
            new StepResult("ok", ShotAction.Click, StepStatus.Failed, 200, 300, Error: "Button #OkButton was not found."),
            new StepResult("wait", ShotAction.Pause, StepStatus.Skipped, 300, 300));

        var some = BaselineCoverage.Of(List("list"), partial);
        Assert.False(some.None);
        Assert.False(some.Complete);
        Assert.StartsWith("Baseline saved for 1 of 2 steps with an element (name).", some.Describe());
        Assert.Equal(Program.NeedsReview, Program.BaselineExitCode(partial, some));

        var full = Run(
            new StepResult("open", ShotAction.Launch, StepStatus.Done, 0, 100),
            new StepResult("name", ShotAction.Type, StepStatus.Done, 100, 200, Element: Element),
            new StepResult("ok", ShotAction.Click, StepStatus.Done, 200, 300, Element: Element with { AutomationId = "OkButton" }),
            new StepResult("wait", ShotAction.Pause, StepStatus.Done, 300, 500));

        var all = BaselineCoverage.Of(List("list"), full);
        Assert.True(all.Complete);
        Assert.Equal("Baseline saved: snapshots of all 2 steps with an element (name, ok).", all.Describe());
        Assert.Equal(Program.Ok, Program.BaselineExitCode(full, all));
    }

    [Fact]
    public void A_baseline_run_that_recorded_nothing_keeps_the_earlier_baseline()
    {
        var baseline = Path.Combine(_folder, ShotListStore.BaselineFolder);
        Directory.CreateDirectory(baseline);
        File.WriteAllText(Path.Combine(baseline, "name.png"), "old");

        var empty = BaselineCoverage.NewFolder(_folder);
        Assert.True(File.Exists(Path.Combine(baseline, "name.png")));
        BaselineCoverage.Finish(_folder, empty, keep: false);

        Assert.False(Directory.Exists(empty));
        Assert.Equal("old", File.ReadAllText(Path.Combine(baseline, "name.png")));

        var recorded = BaselineCoverage.NewFolder(_folder);
        File.WriteAllText(Path.Combine(recorded, "name.png"), "new");
        BaselineCoverage.Finish(_folder, recorded, keep: true);

        Assert.False(Directory.Exists(recorded));
        Assert.Equal("new", File.ReadAllText(Path.Combine(baseline, "name.png")));
    }
}
