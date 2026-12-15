using System.IO;
using Glasstake.Capture;
using Glasstake.Core;
using Glasstake.Editing;
using Glasstake.Editing.Shots;
using Glasstake.Editing.Zoom;
using Glasstake.Export;
using Xunit;

namespace Glasstake.Direct.Tests;

/// <summary>
/// A2 on the real sample app: a zoom anchored to the Export step ("zoom on the Export button, hold until save") is
/// filmed on v1, then re-shot against v2, where Export moved to the right end of the toolbar. The zoom must land on
/// the Export step of the new take and show the moved button, not the place where it was; the export of the version
/// goes through the zoom stage and keeps its size.
/// </summary>
[Collection("Desktop")]
public class ZoomReshootTests
{
    [DesktopFact]
    public async Task A_zoom_on_a_step_follows_the_moved_element_after_a_reshoot()
    {
        var folder = Path.Combine(Path.GetTempPath(), "glasstake-zoom-reshoot-" + Guid.NewGuid().ToString("N"));
        var previous = Environment.GetEnvironmentVariable(RecordingStore.FolderVariable);
        Environment.SetEnvironmentVariable(RecordingStore.FolderVariable, Path.Combine(folder, "Recordings"));

        try
        {
            var store = new ShotListStore(Path.Combine(folder, "ShotLists"));
            var v1List = ReshootTests.Invoice(false, withRefresh: false);
            var v2List = ReshootTests.Invoice(true, withRefresh: false);
            store.Save(v1List);

            var zoom = new AnchoredEdit("zoom-export", AnchorKind.Zoom, new StepAnchor("export", EndStepId: "save"), FollowElement: true, Padding: 24, ZoomLevel: 2, EaseMs: 300);
            var edits = new ShotEdits([zoom]);
            edits.Save(store.FolderOf(v1List.Name));

            var options = new FilmOptions(Framerate: 10, StepDelayMs: 200, FindTimeoutMs: 2000);
            await using var capture = new WgcCaptureService();

            var v1 = await ShotFilm.FilmAsync(capture, v1List, options);
            Assert.False(v1.Take.Failed, string.Join("; ", v1.Take.DescribeFailures()));

            var result = await ShotFilm.ReshootAsync(capture, v2List, edits, options, "Test");
            Assert.False(result.Film.Take.Failed, string.Join("; ", result.Film.Take.DescribeFailures()));

            var exportV1 = v1.Take.Find("export")!;
            var exportV2 = result.Film.Take.Find("export")!;
            var moved = exportV2.Element!.Value.X - exportV1.Element!.Value.X;
            Assert.True(moved > 300, $"The Export button moved by {moved} px.");

            //Placed on the Export step of the new take, following the moved button; never drawn into the version.
            var placed = result.Edits.Placed.Single(s => s.Edit.Id == "zoom-export");
            Assert.Equal(exportV2.StartMs, placed.StartMs);
            Assert.Equal(result.Film.Take.Find("save")!.EndMs, placed.EndMs);
            Assert.Equal(exportV2.Element.Value.X - 24, (int)placed.Area!.Value.X);
            Assert.Contains("follows the element, moved +", placed.Note);
            Assert.DoesNotContain(ReviewFiles.ReadEdit(result.Version.Folder)!.Marks, m => m.Kind == "zoom");
            Assert.Contains("Zoom (2x) on the element of \"export\"", result.Summary);

            //The zoom of each take holds on its own Export button.
            var before = ZoomPlan.For(v1.Recording, null, null, store);
            var after = ZoomPlan.For(result.Version, null, null, store);
            //Sampled at the end of each hold (from the Export step to the end of save), after the 300 ms ease in.
            var spanV1 = Assert.Single(before.Spans);
            var spanV2 = Assert.Single(after.Spans);
            Assert.True(spanV1.EndMs - spanV1.StartMs > 300 && spanV2.EndMs - spanV2.StartMs > 300, $"Holds too short: {spanV1}, {spanV2}.");
            var viewV1 = before.ViewAt(spanV1.EndMs - 1)!.Value;
            var viewV2 = after.ViewAt(spanV2.EndMs - 1)!.Value;

            Assert.True(Contains(viewV1, exportV1.Element.Value), $"v1 view {viewV1} does not show the button at {exportV1.Element}.");
            Assert.True(Contains(viewV2, exportV2.Element.Value), $"v2 view {viewV2} does not show the button at {exportV2.Element}.");
            Assert.True(viewV2.X > viewV1.X, $"The view did not move right: {viewV1} → {viewV2}.");
            Assert.Equal(2, ZoomGeometry.Level(viewV2, result.Version.Width), 3);

            //The export of the version zooms (more frames while it moves) and keeps the even MP4 size.
            var output = Path.Combine(folder, "zoomed.mp4");
            var request = RecordingExport.RequestFor(result.Version, new ExportSettings(ExportFormat.Mp4), null, after, output);
            Assert.True(request.Frames.Count > result.Version.Frames.Count);
            await Exporter.ExportAsync(request);
            Assert.True(new FileInfo(output).Length > 0);
        }
        finally
        {
            Environment.SetEnvironmentVariable(RecordingStore.FolderVariable, previous);

            try
            {
                if (Directory.Exists(folder))
                    Directory.Delete(folder, true);
            }
            catch (IOException)
            {
            }
        }
    }

    private static bool Contains(ZoomRect view, Box element) =>
        element.X >= view.X - 0.5 && element.Y >= view.Y - 0.5 && element.X + element.Width <= view.Right + 0.5 && element.Y + element.Height <= view.Bottom + 0.5;
}
