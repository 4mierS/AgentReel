using System.IO;
using System.Text.Json;
using Glasstake.Direct.Visual;
using Xunit;

namespace Glasstake.Direct.Tests;

/// <summary>
/// Step frames on disk (the shared steps/ format), the visual check over two runs, and how it shows in the drift
/// report. Pictures are synthetic; PNG encoding needs WPF but no desktop.
/// </summary>
public sealed class VisualStepFramesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "glasstake-visual-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, true);
    }

    private static Picture Window(bool newIcon = false)
    {
        var frame = Picture.Filled(160, 100, 240, 240, 240);
        frame.Fill(0, 0, 160, 20, 30, 30, 34);
        frame.Fill(10, 30, 16, 16, 0, 120, 215);

        if (newIcon)
            frame.Fill(14, 34, 8, 8, 255, 255, 255);

        return frame;
    }

    [Fact]
    public void FramesUseTheSharedFormat()
    {
        var frames = new StepFrames(_root);
        frames.Reset();
        frames.Add("open", Window(), 120);
        frames.Add("export/pdf", Window(), 950);

        Assert.True(File.Exists(Path.Combine(_root, "steps", "open.png")));
        Assert.True(File.Exists(Path.Combine(_root, "steps", "export_pdf.png")));

        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(_root, "steps", "steps.json")));
        var first = json.RootElement[0];
        Assert.Equal("open", first.GetProperty("stepId").GetString());
        Assert.Equal("open.png", first.GetProperty("file").GetString());
        Assert.Equal(160, first.GetProperty("width").GetInt32());
        Assert.Equal(100, first.GetProperty("height").GetInt32());
        Assert.Equal(120, first.GetProperty("timeMs").GetInt64());
        Assert.Equal("export/pdf", json.RootElement[1].GetProperty("stepId").GetString());

        var loaded = StepFrames.Load(_root);
        Assert.Equal(2, loaded.Frames.Count);

        //Lossless: the frame reads back pixel for pixel.
        var back = loaded.Read(loaded["open"]!);
        Assert.Equal(Window().Pixels, back.Pixels);
    }

    [Fact]
    public void CheckComparesRunWithBaselineStepByStep()
    {
        var baseline = Path.Combine(_root, "baseline");
        var run = Path.Combine(_root, "runs", "1");

        var before = new StepFrames(baseline);
        before.Add("open", Window(), 100);
        before.Add("export", Window(), 400);
        before.Add("save", Window(), 700);

        var after = new StepFrames(run);
        after.Add("open", Window(), 90);
        after.Add("export", Window(newIcon: true), 380);
        after.Add("extra", Window(), 500);

        var report = VisualDrift.Check(baseline, run, new VisualOptions(), ["open", "export", "save", "extra"]);

        Assert.Equal(["open", "export", "save", "extra"], report.Steps.Select(s => s.StepId));
        Assert.Equal(VisualStatus.Unchanged, report["open"]!.Status);
        Assert.Equal(VisualStatus.Changed, report["export"]!.Status);
        Assert.Equal(VisualStatus.NoFrame, report["save"]!.Status);
        Assert.Equal(VisualStatus.NoBaseline, report["extra"]!.Status);

        //A diff picture for the changed step only, next to the run's frames.
        Assert.Null(report["open"]!.Diff);
        Assert.Equal("visual/export.png", report["export"]!.Diff);
        Assert.True(File.Exists(Path.Combine(run, "visual", "export.png")));
        Assert.Equal("../../baseline/steps/export.png", report["export"]!.Before);
        Assert.True(File.Exists(Path.Combine(run, VisualDriftReport.JsonFile)));
    }

    [Fact]
    public void CheckWithoutBaselineFramesReportsEveryStep()
    {
        var run = Path.Combine(_root, "run");
        new StepFrames(run).Add("open", Window(), 10);

        var report = VisualDrift.Check(Path.Combine(_root, "baseline"), run);

        Assert.Equal(VisualStatus.NoBaseline, Assert.Single(report.Steps).Status);
    }

    [Fact]
    public void CheckSurvivesADifferentWindowSize()
    {
        var baseline = Path.Combine(_root, "baseline");
        var run = Path.Combine(_root, "run");
        new StepFrames(baseline).Add("open", Window(), 10);
        new StepFrames(run).Add("open", Picture.Filled(200, 100, 240, 240, 240), 10);

        var step = Assert.Single(VisualDrift.Check(baseline, run).Steps);

        Assert.Equal(VisualStatus.SizeChanged, step.Status);
        Assert.Contains("200×100", step.Note);
        Assert.NotNull(step.Diff);
    }

    private static ElementSnapshot Snapshot(string id) => new(id, id, "Button", null, ["Window"], new Box(10, 30, 16, 16), "Invoices");

    private static ElementInfo Element(string id) => new(id, id, "Button", null, ["Window"], new Box(10, 30, 16, 16), "Invoices");

    [Fact]
    public void VisualChangeMakesAnUnchangedStepChanged()
    {
        var list = new ShotList
        {
            Name = "export",
            App = new AppTarget(WindowTitle: "Invoices"),
            Steps =
            [
                new ShotStep("open", ShotAction.Click, new Locator(AutomationId: "OpenButton", Snapshot: Snapshot("OpenButton"))),
                new ShotStep("export", ShotAction.Click, new Locator(AutomationId: "ExportButton", Snapshot: Snapshot("ExportButton")))
            ]
        };

        var run = new ShotRun("export", DateTime.Now, 1,
        [
            new StepResult("open", ShotAction.Click, StepStatus.Done, 0, 100, Drift.Unchanged, MatchKind.AutomationId, 100, Element("OpenButton")),
            new StepResult("export", ShotAction.Click, StepStatus.Done, 100, 200, Drift.Unchanged, MatchKind.AutomationId, 100, Element("ExportButton"))
        ]);

        var visual = new VisualDriftReport(3, 16, [],
        [
            new VisualStep("open", VisualStatus.Unchanged, 0, 0, [], "../../baseline/steps/open.png", "steps/open.png", null, "looks the same (score 0 %)"),
            new VisualStep("export", VisualStatus.Changed, 40, 120, [new Box(10, 30, 16, 16)], "../../baseline/steps/export.png", "steps/export.png", "visual/export.png", "looks different in 1 area (16×16 at 10,30; score 40 %, threshold 3 %)")
        ]);

        var structural = DriftReport.Build(list, run, "runs/1");
        Assert.True(structural.CanReshootAsIs);

        var report = DriftReport.Build(list, run, "runs/1", visual);

        Assert.Equal(Drift.Unchanged, report.Items[0].Drift);
        Assert.Equal(Drift.Changed, report.Items[1].Drift);
        Assert.False(report.CanReshootAsIs);
        Assert.Equal(1, report.LooksDifferent);
        Assert.StartsWith("Looks different in 1 area", report.Items[1].Note);
        Assert.Contains("1 step looks different", report.Summary);

        //Paths in the report are relative to the shot list folder.
        Assert.Equal("runs/1/visual/export.png", report.Items[1].Visual!.Diff);
        Assert.Equal("baseline/steps/export.png", report.Items[1].Visual!.Before);
    }
}
