using System.Diagnostics;
using System.IO;
using System.Windows.Automation;
using Glasstake.Capture;
using Glasstake.Core;
using Glasstake.Editing;
using Glasstake.Editing.Shots;
using Xunit;

namespace Glasstake.Direct.Tests;

/// <summary>
/// F1 on a real desktop (P1, dogfooding F3): filming v2 of the sample app with the v1 shot list, whose second step
/// clicks Refresh (gone in v2). Filming must stop there: the customer is not typed and Export is not clicked, the take
/// is kept and marked failed, and a re-shoot makes no version for review.
/// </summary>
[Collection("Desktop")]
public sealed class FilmStopsTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "glasstake-filmstops-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, true);
    }

    [DesktopFact]
    public async Task Filming_stops_at_a_failed_step_and_touches_the_app_no_further()
    {
        using var store = RecordingStore.Use(_folder);
        var list = ReshootTests.Invoice(v2: true);
        await using var capture = new WgcCaptureService();

        //The app stays open, so the test can look at what filming left behind.
        var film = await ShotFilm.FilmAsync(capture, list, new FilmOptions(Framerate: 10, StepDelayMs: 200, CloseApp: false, FindTimeoutMs: 1500));

        try
        {
            var take = film.Take;
            Assert.True(take.Failed);
            Assert.StartsWith("Filming stopped at step \"refresh\" (click): ", take.Failure);
            Assert.Contains("5 later steps were not played.", take.Failure);

            Assert.Equal(StepStatus.Done, take.Find("open")!.Status);
            Assert.Equal(StepStatus.Failed, take.Find("refresh")!.Status);
            Assert.All(take.Steps.Skip(2), step =>
            {
                Assert.Equal(StepStatus.Skipped, step.Status);
                Assert.Equal("not played: step \"refresh\" failed before it", step.Error);
            });

            //Saved with the take, so guide and publish see it later too.
            Assert.Equal(take.Failure, ShotTake.Load(film.Recording.Folder)!.Failure);

            //Nothing after the failed step reached the app: the customer box is empty and no Export dialog opened.
            var windows = AutomationElement.RootElement.FindAll(TreeScope.Children, new PropertyCondition(AutomationElement.ProcessIdProperty, film.Run.ProcessId)).Cast<AutomationElement>().ToList();
            Assert.DoesNotContain(windows, w => w.Current.Name == "Export");

            var main = Assert.Single(windows, w => w.Current.Name.StartsWith("Glasstake Sample", StringComparison.Ordinal));
            var customer = main.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, "CustomerBox"));
            Assert.NotNull(customer);
            Assert.Equal("", ((ValuePattern)customer.GetCurrentPattern(ValuePattern.Pattern)).Current.Value);

            //A guide of it is refused.
            var guide = await Assert.ThrowsAsync<FailedTakeException>(() => Glasstake.Editing.Guides.GuideExport.ExportAsync(
                new Glasstake.Editing.Guides.GuideSource(list, take, film.Recording.Frames, null, ShotEdits.Empty), Path.Combine(_folder, "guide")));
            Assert.Contains("step \"refresh\" failed", guide.Message);
        }
        finally
        {
            Kill(film.Run.ProcessId);
        }
    }

    [DesktopFact]
    public async Task A_reshoot_that_hits_a_failed_step_makes_no_version()
    {
        using var store = RecordingStore.Use(_folder);
        await using var capture = new WgcCaptureService();
        var edits = new ShotEdits([new AnchoredEdit("caption", AnchorKind.Caption, new StepAnchor("export"), "Click Export…")]);

        var failed = await Assert.ThrowsAsync<FailedTakeException>(() =>
            ShotFilm.ReshootAsync(capture, ReshootTests.Invoice(v2: true), edits, new FilmOptions(Framerate: 10, StepDelayMs: 200, FindTimeoutMs: 1500), "Test"));

        Assert.Contains("Filming stopped at step \"refresh\"", failed.Message);
        Assert.Contains("No version was made", failed.Message);
        Assert.NotNull(failed.RecordingId);

        //Only the raw take, marked failed; no version with a pending review.
        var recordings = RecordingStore.Scan().ToList();
        var raw = Assert.Single(recordings);
        Assert.Equal(failed.RecordingId, raw.Id);
        Assert.True(ShotTake.Load(raw.Folder)!.Failed);
        Assert.Null(ReviewFiles.ReadEdit(raw.Folder));
        Assert.Null(Takes.Latest("invoice-export", good: true));
    }

    private static void Kill(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            process.Kill(true);
            process.WaitForExit(5000);
        }
        catch (ArgumentException)
        {
            //Gone already.
        }
    }
}
