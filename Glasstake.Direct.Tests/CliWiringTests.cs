using System.IO;
using System.Text.Json;
using Glasstake.Cli;
using Glasstake.Direct.Registry;
using Glasstake.Direct.Visual;
using Box = Glasstake.Direct.Box;
using Xunit;

namespace Glasstake.Direct.Tests;

/// <summary>
/// B3 wiring without a desktop: the visual check in glasstake check (frames from the structural run, threshold and
/// masks from the registry), the guide in check.json/check.md, and the CLI's new options. Frames are synthetic; PNG
/// encoding needs WPF but no desktop.
/// </summary>
public sealed class CliWiringTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "glasstake-wiring-" + Guid.NewGuid().ToString("N"));

    public CliWiringTests() => Program.WriteJobSummary = false;

    public void Dispose()
    {
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, true);
    }

    private static readonly ElementSnapshot Snapshot = new("ExportButton", "Export", "Button", null, ["Window"], new Box(10, 30, 16, 16), "Invoices", "baseline/export.png");

    private static ShotList List(string name) => new()
    {
        Name = name,
        App = new AppTarget("App.exe"),
        Steps =
        [
            new ShotStep("open", ShotAction.Launch),
            new ShotStep("export", ShotAction.Click, new Locator("ExportButton", ControlType: "Button", Snapshot: Snapshot)),
            new ShotStep("save", ShotAction.Click, new Locator("SaveButton", ControlType: "Button", Snapshot: Snapshot))
        ]
    };

    /// <summary>
    /// A 160×100 window: dark title bar, a blue 16 px icon at 10,30; <paramref name="icon"/> draws a white dot into it,
    /// <paramref name="clock"/> changes a 20×10 area at 130,5 in the title bar.
    /// </summary>
    private static Picture Window(bool icon = false, bool clock = false)
    {
        var frame = Picture.Filled(160, 100, 240, 240, 240);
        frame.Fill(0, 0, 160, 20, 30, 30, 34);
        frame.Fill(10, 30, 16, 16, 0, 120, 215);

        if (icon)
            frame.Fill(14, 34, 8, 8, 255, 255, 255);

        if (clock)
            frame.Fill(130, 5, 20, 10, 250, 250, 250);

        return frame;
    }

    private static void Frames(string folder, params (string Step, Picture Frame)[] frames)
    {
        var set = new StepFrames(folder);
        set.Reset();

        foreach (var (step, frame) in frames)
            set.Add(step, frame, 100);
    }

    private static StepResult Done(string id, ShotAction action) =>
        new(id, action, StepStatus.Done, 0, 100, action == ShotAction.Launch ? null : Drift.Unchanged, MatchKind.AutomationId, 100,
            new ElementInfo("ExportButton", "Export", "Button", null, ["Window"], new Box(10, 30, 16, 16), "Invoices"));

    /// <summary>
    /// A registry with one video per (id, json of its extra settings); each video's shot list has a baseline with
    /// three step frames. The structural runner is faked: it writes run.json and the frames <paramref name="run"/>
    /// gives for the video, as the real run does with stepFrames on.
    /// </summary>
    private async Task<CheckResult> CheckAsync(string videos, Func<string, (string, Picture)[]> run, bool baselineFrames = true)
    {
        var registryFile = Path.Combine(_folder, VideoRegistry.FileName);
        Directory.CreateDirectory(_folder);
        File.WriteAllText(registryFile, $$"""{ "videos": [ {{videos}} ] }""");
        var registry = VideoRegistry.Load(registryFile);

        foreach (var video in registry.Videos)
        {
            var folder = registry.ShotListFolder(video);

            if (File.Exists(Path.Combine(folder, ShotList.FileName)))
                continue;

            List(video.ShotList.Split('/')[^1]).Save(folder);

            if (baselineFrames)
                Frames(Path.Combine(folder, ShotListStore.BaselineFolder), ("open", Window()), ("export", Window()), ("save", Window()));
        }

        var structure = new StructuralCheck((list, folder, output, token) =>
        {
            var shot = new ShotRun(list.Name, DateTime.Now, 1, list.Steps.Select(s => Done(s.Id, s.Action)).ToList());
            File.WriteAllText(Path.Combine(output, StructuralCheck.RunFile), JsonSerializer.Serialize(shot, ShotList.Json));
            Frames(output, run(list.Name));

            var report = DriftReport.Build(list, shot, Path.GetRelativePath(folder, output).Replace('\\', '/'));
            return Task.FromResult(report);
        });

        return await new RegistryCheck([structure, new VisualCheck()]).RunAsync(registry, Path.Combine(_folder, "out"));
    }

    [Fact]
    public async Task A_new_icon_changes_the_video_even_when_every_element_is_found()
    {
        var result = await CheckAsync("""
            { "id": "same", "shotList": "lists/same" },
            { "id": "icon", "shotList": "lists/icon" }
            """, name => name == "icon"
            ? [("open", Window()), ("export", Window(icon: true)), ("save", Window())]
            : [("open", Window()), ("export", Window()), ("save", Window())]);

        var same = result.Videos.Single(s => s.Id == "same");
        Assert.Equal(VideoStatus.Unchanged, same.Status);
        Assert.Empty(same.Warnings);

        var icon = result.Videos.Single(s => s.Id == "icon");
        Assert.Equal(VideoStatus.Changed, icon.Status);
        var reason = Assert.Single(icon.Reasons);
        Assert.Equal((VisualCheck.Name, "looks-different", "export", VideoStatus.Changed), (reason.Source, reason.Kind, reason.StepId, reason.Effect));
        Assert.StartsWith("Looks different in 1 area", reason.Note);
        Assert.EndsWith(".", reason.Note);

        Assert.Equal("icon/visual.json", icon.Reports[VisualCheck.Name]);
        Assert.True(File.Exists(Path.Combine(_folder, "out", "icon", "visual", "export.png")));
        Assert.Equal(["icon"], result.ToReshoot);

        //The drift report of the same run now shows the look: the step counts as changed, with the diff picture.
        using var drift = JsonDocument.Parse(File.ReadAllText(Path.Combine(_folder, "out", "icon", DriftReport.JsonFile)));
        var export = drift.RootElement.GetProperty("items").EnumerateArray().Single(s => s.GetProperty("stepId").GetString() == "export");
        Assert.Equal("changed", export.GetProperty("drift").GetString());
        Assert.Equal("changed", export.GetProperty("visual").GetProperty("status").GetString());
        Assert.Contains("visual/export.png", File.ReadAllText(Path.Combine(_folder, "out", "icon", DriftReport.HtmlFile)));
    }

    [Fact]
    public async Task Threshold_and_masks_come_from_the_registry()
    {
        var result = await CheckAsync("""
            { "id": "masked", "shotList": "lists/a", "masks": [ { "x": 125, "y": 0, "width": 35, "height": 20 } ] },
            { "id": "other-step", "shotList": "lists/a", "masks": [ { "x": 125, "y": 0, "width": 35, "height": 20, "step": "open" } ] },
            { "id": "lenient", "shotList": "lists/a", "visualThreshold": 100 },
            { "id": "strict", "shotList": "lists/a" }
            """, _ => [("open", Window()), ("export", Window(clock: true)), ("save", Window())]);

        var status = result.Videos.ToDictionary(k => k.Id, v => v.Status);
        Assert.Equal(VideoStatus.Unchanged, status["masked"]);
        Assert.Equal(VideoStatus.Changed, status["other-step"]);
        Assert.Equal(VideoStatus.Unchanged, status["lenient"]);
        Assert.Equal(VideoStatus.Changed, status["strict"]);

        var options = VisualCheck.Options(VideoRegistry.Parse("""{ "videos": [ { "id": "a", "shotList": "a", "visualThreshold": 1.5, "masks": [ { "x": 1, "y": 2, "width": 3, "height": 4, "step": "s" } ] } ] }""", Path.Combine(_folder, "x.json")).Videos[0]);
        Assert.Equal(1.5, options.Threshold);
        Assert.Equal(new VisualMask(1, 2, 3, 4, "s"), Assert.Single(options.Masks));
        Assert.Equal(VisualCheck.DefaultThreshold, VisualCheck.Options(new RegisteredVideo("a", "a")).Threshold);
    }

    [Fact]
    public async Task A_new_window_size_and_a_step_without_a_baseline_frame_change_the_video()
    {
        var result = await CheckAsync("""{ "id": "a", "shotList": "lists/a" }""",
            _ => [("open", Picture.Filled(200, 100, 240, 240, 240)), ("export", Window()), ("save", Window()), ("extra", Window())]);

        var video = Assert.Single(result.Videos);
        Assert.Equal(VideoStatus.Changed, video.Status);
        Assert.Equal([("open", "window-size")], video.Reasons.Select(s => (s.StepId, s.Kind)));

        //A step the baseline never saw only counts when it is a step of the list; "extra" is not.
        var report = new VisualDriftReport(3, 16, [], [
            new VisualStep("new", VisualStatus.NoBaseline, 0, 0, [], null, "steps/new.png", null, "No baseline frame to compare with."),
            new VisualStep("failed", VisualStatus.NoFrame, 0, 0, [], "../baseline/steps/failed.png", null, null, "No frame in this run."),
            new VisualStep("both-missing", VisualStatus.NoBaseline, 0, 0, [], null, null, null, "No baseline frame to compare with."),
            new VisualStep("same", VisualStatus.Unchanged, 0.4, 1, [], "a", "b", null, "looks the same")
        ]);
        var reason = Assert.Single(VisualCheck.Reasons(report));
        Assert.Equal(("new", "no-baseline-frame", VideoStatus.Changed), (reason.StepId, reason.Kind, reason.Effect));
    }

    [Fact]
    public async Task Without_baseline_frames_only_the_structure_counts_and_the_check_says_so()
    {
        var result = await CheckAsync("""{ "id": "old", "shotList": "lists/old" }""",
            _ => [("open", Window()), ("export", Window(icon: true)), ("save", Window())], baselineFrames: false);

        var video = Assert.Single(result.Videos);
        Assert.Equal(VideoStatus.Unchanged, video.Status);
        Assert.Contains("no step frames", Assert.Single(video.Warnings));
        Assert.False(video.Reports.ContainsKey(VisualCheck.Name));
    }

    [Fact]
    public void The_guide_of_a_reshot_video_is_in_check_json_and_check_md()
    {
        var result = new CheckResult("glasstake.json", new DateTime(2026, 12, 13), [
            new VideoResult("png", null, VideoStatus.Changed, [new CheckReason(VisualCheck.Name, VideoStatus.Changed, "looks-different", "Looks different.", "export")], new Dictionary<string, string>(), [],
                Reshoot: new PendingVersion(PendingVersion.Pending, "t", "t edit 1", null, "png/png.mp4", true, "All placed.", new PrivacyCheck(true, 0, 0, []),
                    new PendingGuide("png/guide/guide.md", 6, 5, 2, 1, "1 finding | still visible"))),
            new VideoResult("broken-guide", null, VideoStatus.Changed, [], new Dictionary<string, string>(), [],
                Reshoot: new PendingVersion(PendingVersion.Pending, "t", "t edit 1", null, null, true, "All placed.", null, new PendingGuide(null, 0, 0, 0, 0, null, "No frames.")))
        ]);

        var md = result.ToMarkdown();
        Assert.Contains("| Video | Version | Note | Privacy | Guide |", md);
        Assert.Contains("`png/guide/guide.md`: 6 steps, 5 screenshots, 2 files changed, 1 findings covered. ⚠ 1 finding \\| still visible |", md);
        Assert.Contains("| Guide not written: No frames. |", md);

        using var json = JsonDocument.Parse(result.ToJson());
        var guide = json.RootElement.GetProperty("videos")[0].GetProperty("reshoot").GetProperty("guide");
        Assert.Equal("png/guide/guide.md", guide.GetProperty("path").GetString());
        Assert.Equal(2, guide.GetProperty("changed").GetInt32());
        Assert.Equal("No frames.", json.RootElement.GetProperty("videos")[1].GetProperty("reshoot").GetProperty("guide").GetProperty("error").GetString());
    }

    [Fact]
    public async Task The_guide_options_are_checked()
    {
        var folder = Path.Combine(_folder, "list");
        List("never-filmed-" + Guid.NewGuid().ToString("N")).Save(folder);

        var options = Options.Parse(["--guide", "docs", "--language", "de"]);
        Assert.Equal(("docs", "de"), (options.Guide, options.Language));
        Assert.Equal("de", Program.Culture("DE")!.Name);
        Assert.Null(Program.Culture(null));

        await Assert.ThrowsAsync<ArgumentException>(() => Program.RunAsync(["drift", folder, "--guide", "docs"]));
        await Assert.ThrowsAsync<ArgumentException>(() => Program.RunAsync(["guide", folder, "--language", "fr"]));
        await Assert.ThrowsAsync<ArgumentException>(() => Program.RunAsync(["check", _folder, "--guide", "docs"]));

        var never = await Assert.ThrowsAsync<InvalidOperationException>(() => Program.RunAsync(["guide", folder]));
        Assert.Contains("never filmed", never.Message);
    }
}
