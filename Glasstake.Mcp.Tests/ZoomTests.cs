using System.IO;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Glasstake.Core;
using Glasstake.Direct;
using Glasstake.Editing;
using Glasstake.Editing.Shots;
using Glasstake.Editing.Zoom;
using Glasstake.Export;
using ModelContextProtocol;
using Xunit;
using DirectBox = Glasstake.Direct.Box;

namespace Glasstake.Mcp.Tests;

/// <summary>
/// Zoom and pan anchored to steps (A2): the pure geometry and easing, the crop-and-scale renderer, zooms placed on a
/// take (and on a re-shot take where the element moved), the export stage and the agent's review-before-apply path.
/// Synthetic takes in their own stores; no desktop.
/// </summary>
public sealed class ZoomTests : IDisposable
{
    private const int Width = 160;
    private const int Height = 100;

    private readonly string _folder = Path.Combine(Path.GetDirectoryName(TestFolders.Recordings)!, "Zoom-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly ShotListStore _store;

    public ZoomTests()
    {
        Directory.CreateDirectory(_folder);
        _store = new ShotListStore(Path.Combine(_folder, "ShotLists"));
    }

    #region Geometry

    [Fact]
    public void Fit_keeps_the_frame_shape_and_never_zooms_closer_than_3x()
    {
        //A wide target: the view grows to 16:10 around it.
        var wide = ZoomGeometry.View(new ZoomRect(100, 100, 900, 100), 40, null, 1280, 800);
        Assert.Equal(1.6, wide.Width / wide.Height, 6);
        Assert.Equal(550, wide.CenterX, 6);
        Assert.Equal(980, wide.Width, 6);

        //A small button: at most 3x.
        var small = ZoomGeometry.View(new ZoomRect(600, 380, 80, 24), 10, null, 1280, 800);
        Assert.Equal(3, ZoomGeometry.Level(small, 1280), 6);
        Assert.Equal(640, small.CenterX, 6);
        Assert.Equal(392, small.CenterY, 6);

        //Larger than the frame: the whole frame.
        Assert.True(ZoomGeometry.View(new ZoomRect(0, 0, 1280, 800), 100, null, 1280, 800).IsFull(1280, 800));
    }

    [Fact]
    public void A_level_shows_that_part_of_the_frame_and_slides_inside_near_an_edge()
    {
        var center = ZoomGeometry.View(new ZoomRect(620, 390, 40, 20), 0, 2, 1280, 800);
        Assert.Equal(new ZoomRect(320, 200, 640, 400), center);

        //Near the bottom right corner the view slides in instead of showing black borders.
        var corner = ZoomGeometry.View(new ZoomRect(1240, 780, 40, 20), 0, 2, 1280, 800);
        Assert.Equal(new ZoomRect(640, 400, 640, 400), corner);

        //Levels are kept between 1 and 8.
        Assert.True(ZoomGeometry.View(new ZoomRect(0, 0, 10, 10), 0, 0.5, 1280, 800).IsFull(1280, 800));
        Assert.Equal(8, ZoomGeometry.Level(ZoomGeometry.View(new ZoomRect(0, 0, 10, 10), 0, 20, 1280, 800), 1280), 6);
    }

    [Fact]
    public void The_ease_starts_and_ends_slowly_and_is_symmetric()
    {
        Assert.Equal(0, ZoomGeometry.Ease(0));
        Assert.Equal(1, ZoomGeometry.Ease(1));
        Assert.Equal(0.5, ZoomGeometry.Ease(0.5), 9);
        Assert.Equal(0, ZoomGeometry.Ease(-1));
        Assert.Equal(1, ZoomGeometry.Ease(2));

        for (var i = 1; i <= 100; i++)
        {
            Assert.True(ZoomGeometry.Ease(i / 100.0) >= ZoomGeometry.Ease((i - 1) / 100.0));
            Assert.Equal(1 - ZoomGeometry.Ease(1 - i / 100.0), ZoomGeometry.Ease(i / 100.0), 9);
        }

        //Slow at both ends: the first and last tenth move less than a linear ease.
        Assert.True(ZoomGeometry.Ease(0.1) < 0.1);
        Assert.True(ZoomGeometry.Ease(0.9) > 0.9);
    }

    #endregion

    #region Track

    private static readonly ZoomRect Left = new(0, 0, 640, 400);
    private static readonly ZoomRect Right = new(640, 400, 640, 400);

    [Fact]
    public void A_zoom_eases_in_holds_and_eases_out()
    {
        var track = new ZoomTrack([new ZoomSpan(1000, 3000, Left, 500)], 1280, 800);

        Assert.Null(track.ViewAt(0));
        Assert.Null(track.ViewAt(1000));

        var halfway = track.ViewAt(1250)!.Value;
        Assert.Equal(960, halfway.Width, 6);

        Assert.Equal(Left, track.ViewAt(1500));
        Assert.Equal(Left, track.ViewAt(2999));
        Assert.Equal(Left, track.ViewAt(3000));
        Assert.Equal(960, track.ViewAt(3250)!.Value.Width, 6);
        Assert.Null(track.ViewAt(3500));
        Assert.Null(track.ViewAt(60_000));

        Assert.Equal(new[] { (1000.0, 1500.0), (3000.0, 3500.0) }, track.Moving().ToArray());
    }

    [Fact]
    public void Two_zooms_in_a_row_pan_from_one_to_the_next_without_zooming_out()
    {
        var track = new ZoomTrack([new ZoomSpan(1000, 3000, Left, 400), new ZoomSpan(3000, 5000, Right, 400)], 1280, 800);

        for (var t = 1400; t <= 5000; t += 50)
        {
            var view = track.ViewAt(t);
            Assert.NotNull(view);
            Assert.Equal(640, view!.Value.Width, 6);
        }

        Assert.Equal(Left, track.ViewAt(3000));
        Assert.Equal(new ZoomRect(320, 200, 640, 400), track.ViewAt(3200));
        Assert.Equal(Right, track.ViewAt(3400));
        Assert.Null(track.ViewAt(5400));
    }

    [Fact]
    public void A_later_zoom_cuts_an_earlier_one_and_a_short_zoom_stops_halfway()
    {
        var track = new ZoomTrack([new ZoomSpan(0, 2000, Left, 0), new ZoomSpan(1000, 1100, Right, 1000)], 1280, 800);

        Assert.Equal([new ZoomSpan(0, 1000, Left, 0), new ZoomSpan(1000, 1100, Right, 1000)], track.Spans);
        Assert.Equal(Left, track.ViewAt(500));

        //Right starts at 1000 but ends at 1100 after a tenth of its ease: then it eases out from where it got.
        var at1100 = track.ViewAt(1100)!.Value;
        Assert.True(at1100.X > 0 && at1100.X < 640);
        Assert.Null(track.ViewAt(2100));
    }

    [Fact]
    public void Splitting_keeps_the_duration_and_splits_only_while_the_view_moves()
    {
        var track = new ZoomTrack([new ZoomSpan(1000, 3000, Left, 500)], 1280, 800);
        var delays = new[] { 400, 2000, 3000, 1000 };
        var split = track.Split(delays, 100);

        Assert.Equal(delays.Sum(), split.Sum(s => s.DelayMs));
        Assert.All(split, s => Assert.True(s.DelayMs > 0));

        //Frame 0 is before the zoom: one piece, no view.
        Assert.Single(split, s => s.Index == 0);
        Assert.Null(split.Single(s => s.Index == 0).View);

        //While a view moves, no piece is longer than the step; each piece starts where the one before ended.
        foreach (var (start, end) in track.Moving())
            Assert.All(split.Where(w => w.StartMs >= start && w.StartMs < end), s => Assert.True(s.DelayMs <= 100));

        for (var i = 1; i < split.Count; i++)
            Assert.Equal(split[i - 1].StartMs + split[i - 1].DelayMs, split[i].StartMs);

        //Held parts stay one frame: the 1500–2400 part of frame 1 is one piece.
        Assert.Contains(split, s => s.Index == 1 && s.StartMs == 1500 && s.DelayMs == 900 && s.View == Left);
    }

    #endregion

    #region Renderer

    [Fact]
    public void No_view_copies_the_frame_and_a_view_scales_it_up_bilinear()
    {
        var source = Enumerable.Range(0, 16).Select(i => 0xFF000000u | (uint)(i * 16)).ToArray();
        var target = new uint[16];

        ZoomRenderer.Render(source, 4, 4, null, target);
        Assert.Equal(source, target);

        ZoomRenderer.Render(source, 4, 4, ZoomRect.Full(4, 4), target);
        Assert.Equal(source, target);

        //2x on the top left quarter: the four source pixels 0, 16 / 64, 80 spread over 4x4 (samples stay inside the
        //view, so the right and bottom edges repeat them instead of mixing in pixels outside), alpha kept.
        ZoomRenderer.Render(source, 4, 4, new ZoomRect(0, 0, 2, 2), target);
        Assert.Equal(new uint[] { 0, 4, 12, 16, 16, 20, 28, 32, 48, 52, 60, 64, 64, 68, 76, 80 }, target.Select(s => s & 0xFF).ToArray());
        Assert.All(target, p => Assert.Equal(0xFFu, p >> 24));

        //Deterministic.
        var again = new uint[16];
        ZoomRenderer.Render(source, 4, 4, new ZoomRect(0, 0, 2, 2), again);
        Assert.Equal(target, again);
    }

    [Fact]
    public void The_painter_keeps_the_size_and_gives_each_frame_its_view()
    {
        var painter = new ZoomPainter([null, new ZoomRect(2, 2, 2, 2)]);
        Assert.Equal((4, 4), painter.OutputSize(4, 4));

        var source = Enumerable.Range(0, 16).Select(i => 0xFF000000u | (uint)i).ToArray();
        var first = new uint[16];
        var second = new uint[16];
        painter.Paint(source, 4, 4, first);
        painter.Paint(source, 4, 4, second);

        Assert.Equal(source, first);
        Assert.Equal(source[0] & 0xFF, 0u);
        Assert.Equal(10u, second[0] & 0xFF);
        Assert.Equal(15u, second[15] & 0xFF);
    }

    #endregion

    #region Anchored to steps

    private static ShotList List() => new()
    {
        Name = "zoom-demo",
        App = new AppTarget(@"C:\Apps\Invoices.exe"),
        Steps =
        [
            new ShotStep("open", ShotAction.Launch),
            new ShotStep("customer", ShotAction.Type, new Locator("CustomerBox", "Customer", "Edit"), "Acme Corp"),
            new ShotStep("export", ShotAction.Click, new Locator("ExportButton", "Export", "Button"))
        ]
    };

    /// <param name="export">Where the Export button is in this take.</param>
    private static ShotTake Take(DirectBox export) => new("zoom-demo", new DateTime(2026, 12, 15), new DirectBox(0, 0, Width, Height),
    [
        new TakeStep("open", ShotAction.Launch, StepStatus.Done, 0, 400),
        new TakeStep("customer", ShotAction.Type, StepStatus.Done, 400, 800, new DirectBox(20, 20, 60, 16)),
        new TakeStep("export", ShotAction.Click, StepStatus.Done, 800, 1200, export)
    ]);

    private static AnchoredEdit ZoomOnExport(double? level = 2) =>
        new("zoom-export", AnchorKind.Zoom, new StepAnchor("customer", EndStepId: "export"), FollowElement: true, ElementStepId: "export", Padding: 4, ZoomLevel: level, EaseMs: 200);

    [Fact]
    public void A_zoom_follows_its_element_and_is_never_drawn_as_an_overlay()
    {
        var take = Take(new DirectBox(100, 60, 40, 16));
        var resolution = Anchors.Resolve([ZoomOnExport()], take, 1200, Width, Height, Take(new DirectBox(20, 60, 40, 16)));

        var placed = Assert.Single(resolution.Placed);
        Assert.Equal((400, 1200), (placed.StartMs, placed.EndMs));
        Assert.Equal(new System.Windows.Rect(96, 56, 48, 24), placed.Area);
        Assert.Contains("moved +80, 0 px", placed.Note);

        var state = Anchors.ToState(resolution.Placed);
        Assert.Empty(state.Overlays);
        Assert.Empty(state.Operations);

        Assert.Equal("Zoom (2x) on the element of \"export\" on step \"customer\" to the end of \"export\"", ZoomOnExport().Describe());
        Assert.StartsWith("Zoom (fit) on 10, 10, 50x20", new AnchoredEdit("z", AnchorKind.Zoom, new StepAnchor("open"), Area: new DirectBox(10, 10, 50, 20)).Describe());
    }

    [Fact]
    public void A_zoom_is_saved_in_edits_json_with_its_kind_and_values()
    {
        var edits = new ShotEdits([ZoomOnExport(1.5)]);
        var json = JsonSerializer.Serialize(edits, ShotList.Json);

        Assert.Contains("\"kind\": \"zoom\"", json);
        Assert.Contains("\"zoomLevel\": 1.5", json);
        Assert.Contains("\"easeMs\": 200", json);
        Assert.Equal(edits.Edits[0], JsonSerializer.Deserialize<ShotEdits>(json, ShotList.Json)!.Edits[0]);

        //Older edits.json files (no zoom fields) still load.
        var old = JsonSerializer.Deserialize<ShotEdits>("""{"edits":[{"id":"c","kind":"caption","at":{"stepId":"open"},"text":"Hi"}]}""", ShotList.Json)!;
        Assert.Null(old.Edits[0].ZoomLevel);
        Assert.Null(old.Edits[0].EaseMs);
    }

    [Fact]
    public void After_a_reshoot_the_zoom_lands_on_the_moved_element()
    {
        using var recordings = TestFolders.OwnStore();
        var folder = SaveShotList([ZoomOnExport(2)]);

        //v1: Export at the right; v2 (the re-shoot): Export moved to the left.
        var v1 = NewTake(Take(new DirectBox(100, 60, 40, 16)));
        var v2 = NewTake(Take(new DirectBox(10, 60, 40, 16)));

        var before = Assert.Single(ZoomPlan.List(v1, store: _store));
        var after = Assert.Single(ZoomPlan.List(v2, store: _store));

        Assert.Equal((400, 1200), (before.StartMs, after.EndMs));
        //2x around the padded button (center y 68), slid inside the frame at the right edge and at the left edge.
        Assert.Equal(new ZoomRect(80, 43, 80, 50), before.View);
        Assert.Equal(new ZoomRect(0, 43, 80, 50), after.View);
        Assert.Equal(Path.Combine(folder, ShotEdits.FileName), Path.Combine(ZoomPlan.Locate(v2, _store).ShotListFolder!, ShotEdits.FileName));

        //The exported picture: during the hold the frame shows the right (v1) or left (v2) bottom quarter.
        var track = ZoomPlan.For(v2, null, null, _store);
        Assert.Equal(new ZoomRect(0, 43, 80, 50), track.ViewAt(1000));
        Assert.Null(track.ViewAt(100));
    }

    [Fact]
    public void A_version_of_the_take_gets_the_zoom_at_its_own_times_and_a_missing_step_drops_it()
    {
        using var recordings = TestFolders.OwnStore();
        SaveShotList([ZoomOnExport(2), new AnchoredEdit("zoom-gone", AnchorKind.Zoom, new StepAnchor("refresh"), FollowElement: true)]);
        var take = NewTake(Take(new DirectBox(100, 60, 40, 16)));

        //A version without the first 300 ms.
        var frames = Timeline.Trim(take.Frames, 300, take.Duration);
        var version = RecordingLibrary.Derive(take, frames, new EditRecord("", "", "trim", ["Trimmed"], Timeline.Spans(frames, 300), [], DateTime.Now));

        var entries = ZoomPlan.List(version, store: _store);
        var zoom = entries.Single(s => s.Id == "zoom-export");
        Assert.Equal((100, 900), (zoom.StartMs, zoom.EndMs));

        var gone = entries.Single(s => s.Id == "zoom-gone");
        Assert.Null(gone.StartMs);
        Assert.Contains("refresh", gone.Note);

        Assert.Single(ZoomPlan.For(version, null, null, _store).Spans);
    }

    #endregion

    #region Export

    [Fact]
    public void The_export_splits_frames_while_zooming_and_keeps_size_and_duration()
    {
        using var recordings = TestFolders.OwnStore();
        SaveShotList([ZoomOnExport(2)]);
        var take = NewTake(Take(new DirectBox(100, 60, 40, 16)));
        var track = ZoomPlan.For(take, null, null, _store);

        var plain = RecordingExport.RequestFor(take, new ExportSettings(ExportFormat.Mp4), null, null, "out.mp4");
        var zoomed = RecordingExport.RequestFor(take, new ExportSettings(ExportFormat.Mp4), null, track, "out.mp4");

        Assert.Equal(take.Frames.Count, plain.Frames.Count);
        Assert.True(zoomed.Frames.Count > plain.Frames.Count);
        Assert.Equal(plain.Frames.Sum(s => s.DelayMs), zoomed.Frames.Sum(s => s.DelayMs));
        Assert.Equal(plain.OutputSize, zoomed.OutputSize);
        Assert.IsType<ZoomPainter>(zoomed.Painter);

        //Zoom first, then the look: the look's size wins.
        var styled = RecordingExport.RequestFor(take, ExportChoices.Resolve(null, ExportFormat.Mp4, maxWidth: 81), new Glasstake.Editing.Style.VideoStyle("#FFFFFF", null, Padding: 10, CornerRadius: 0, Shadow: 0), track, "out.mp4");
        Assert.Equal(0, styled.OutputSize.Width % 2);
        Assert.True(styled.OutputSize.Width <= 81);
    }

    [Fact]
    public void A_hand_recording_zooms_its_area_and_every_edit_of_it_too()
    {
        using var recordings = TestFolders.OwnStore();
        var original = NewRecording(halves: true);
        new ManualZooms([new ManualZoom("m1", 200, 800, new DirectBox(80, 50, 80, 50), Level: 2, EaseMs: 0)]).Save(original.Folder);

        //Exports find zooms.json without a shot list store.
        var track = ZoomPlan.For(original);
        Assert.NotNull(track);
        Assert.Equal(new ZoomRect(80, 50, 80, 50), track!.ViewAt(500));
        Assert.Null(track.ViewAt(900));

        //The preview of the export at 500 ms shows only the right (blue) half, scaled up.
        var png = ZoomStage.PreviewPng(original, 500, Width, track);
        var pixels = Decode(png);
        Assert.All(pixels, p => Assert.Equal(0xFF0000FFu, p));

        //An edit without the first 100 ms: the zoom moves 100 ms earlier.
        var frames = Timeline.Trim(original.Frames, 100, original.Duration);
        var edit = RecordingLibrary.Derive(original, frames, new EditRecord("", "", "trim", ["Trimmed"], Timeline.Spans(frames, 100), [], DateTime.Now));
        var span = Assert.Single(ZoomPlan.For(edit)!.Spans);
        Assert.Equal((100, 700), (span.StartMs, span.EndMs));
        Assert.Equal(300, ZoomPlan.ToOriginal(edit, ZoomPlan.Locate(edit), 200));

        //A real GIF export of the edit goes through the zoom stage.
        var output = Path.Combine(_folder, "zoomed.gif");
        Assert.IsType<ZoomPainter>(RecordingExport.RequestFor(edit, ExportFormat.Gif, output).Painter);
        RecordingExport.ExportAsync(edit, ExportFormat.Gif, output).GetAwaiter().GetResult();
        Assert.True(new FileInfo(output).Length > 0);
    }

    #endregion

    #region Review before apply

    [Fact]
    public async Task Adding_a_zoom_makes_a_review_edit_and_saves_nothing_until_the_user_keeps_it()
    {
        using var recordings = TestFolders.OwnStore();
        var folder = SaveShotList([]);
        var take = NewTake(Take(new DirectBox(100, 60, 40, 16)));
        var editsBefore = File.ReadAllText(Path.Combine(folder, ShotEdits.FileName));

        var proposal = ZoomTools.Build(take, _store, "customer", "export", true, null, null, null, null, null, null, 2, 40, 300);
        var zoom = Assert.Single(proposal.Add);
        Assert.Equal(AnchorKind.Zoom, zoom.Kind);
        Assert.True(zoom.FollowElement);
        Assert.Equal("export", zoom.At.EndStepId);

        var (review, summary) = await ZoomTools.RenderAsync(take, proposal, "Show where the customer goes.", _store);
        Assert.StartsWith("Show where the customer goes.\nAdd zoom (2x) on the element of \"customer\"", summary);

        //The review edit: the zoom painted in (more frames while it moves), marked so the export does not zoom twice.
        var edit = ReviewFiles.ReadEdit(review.Folder)!;
        Assert.Equal("add_zoom", edit.Tool);
        Assert.Equal(take.Id, edit.OriginalId);
        Assert.True(review.Frames.Count > take.Frames.Count);
        Assert.Equal(take.Duration, review.Duration);
        Assert.True(ZoomPlan.IsBaked(review));
        Assert.Null(ZoomPlan.For(review));
        Assert.Equal(editsBefore, File.ReadAllText(Path.Combine(folder, ShotEdits.FileName)));

        //A held frame is zoomed (other pixels than the take's); a frame before the zoom is unchanged.
        Assert.NotEqual(Decode(File.ReadAllBytes(take.Frames[^2].Path)), Decode(File.ReadAllBytes(review.Frames[^2].Path)));
        Assert.Equal(Decode(File.ReadAllBytes(take.Frames[0].Path)), Decode(File.ReadAllBytes(review.Frames[0].Path)));

        var source = ZoomPlan.Locate(review, _store);
        Assert.Equal(ProposalState.Pending, ZoomTools.Decide(ZoomProposal.Load(review.Folder)!, "pending", review.Folder, source).State);
        Assert.Equal(editsBefore, File.ReadAllText(Path.Combine(folder, ShotEdits.FileName)));

        var applied = ZoomTools.Decide(ZoomProposal.Load(review.Folder)!, "accepted", review.Folder, source);
        Assert.Equal(ProposalState.Applied, applied.State);
        Assert.Equal(zoom, Assert.Single(ShotEdits.Load(folder).Edits));

        //Applied once.
        ZoomTools.Decide(ZoomProposal.Load(review.Folder)!, "accepted", review.Folder, source);
        Assert.Single(ShotEdits.Load(folder).Edits);

        //Removing goes through a review too.
        var remove = new ZoomProposal("zoom-demo", take.Id, [], [], [zoom.Id]);
        var (removal, _) = await ZoomTools.RenderAsync(take, remove, null, _store);
        Assert.Equal(take.Frames.Count, removal.Frames.Count);
        Assert.Single(ShotEdits.Load(folder).Edits);
        ZoomTools.Decide(ZoomProposal.Load(removal.Folder)!, "accepted", removal.Folder, ZoomPlan.Locate(removal, _store));
        Assert.Empty(ShotEdits.Load(folder).Edits);
    }

    [Theory]
    [InlineData("rejected")]
    [InlineData("feedback")]
    public async Task A_rejected_zoom_changes_nothing(string verdict)
    {
        using var recordings = TestFolders.OwnStore();
        var original = NewRecording(halves: true);
        var proposal = ZoomTools.Build(original, _store, null, null, true, 80, 50, 80, 50, 200, 800, null, 0, 0);
        Assert.Single(proposal.AddManual);

        var (review, _) = await ZoomTools.RenderAsync(original, proposal, null, _store);
        var decided = ZoomTools.Decide(ZoomProposal.Load(review.Folder)!, verdict, review.Folder, ZoomPlan.Locate(review, _store));

        Assert.Equal(ProposalState.Rejected, decided.State);
        Assert.False(File.Exists(Path.Combine(original.Folder, ManualZooms.FileName)));
        Assert.Equal(ProposalState.Rejected, ZoomTools.Decide(decided, "accepted", review.Folder, ZoomPlan.Locate(review, _store)).State);
        Assert.False(File.Exists(Path.Combine(original.Folder, ManualZooms.FileName)));

        //The review showed the zoom: at 500 ms only the blue half.
        var held = review.Frames[Timeline.FrameAt(review.Frames, 500)];
        Assert.All(Decode(File.ReadAllBytes(held.Path)), p => Assert.Equal(0xFF0000FFu, p));
    }

    [Fact]
    public void Bad_zooms_are_refused_with_a_message_for_the_agent()
    {
        using var recordings = TestFolders.OwnStore();
        SaveShotList([]);
        var take = NewTake(Take(new DirectBox(100, 60, 40, 16)));
        var hand = NewRecording(halves: false);

        Assert.Contains("refresh", Assert.Throws<McpException>(() => ZoomTools.Build(take, _store, "refresh", null, true, null, null, null, null, null, null, null, 40, 500)).Message);
        Assert.Contains("between 1 and 8", Assert.Throws<McpException>(() => ZoomTools.Build(take, _store, "export", null, true, null, null, null, null, null, null, 12, 40, 500)).Message);
        Assert.Contains("easeMs", Assert.Throws<McpException>(() => ZoomTools.Build(take, _store, "export", null, true, null, null, null, null, null, null, 2, 40, 9000)).Message);
        Assert.Contains("element", Assert.Throws<McpException>(() => ZoomTools.Build(take, _store, "open", null, true, null, null, null, null, null, null, 2, 40, 500)).Message);
        Assert.Contains("stepId", Assert.Throws<McpException>(() => ZoomTools.Build(take, _store, null, null, true, null, null, null, null, null, null, 2, 40, 500)).Message);
        Assert.Contains("not filmed from a shot list", Assert.Throws<McpException>(() => ZoomTools.Build(hand, _store, "export", null, true, null, null, null, null, null, null, 2, 40, 500)).Message);
        Assert.Contains("startMs and endMs", Assert.Throws<McpException>(() => ZoomTools.Build(hand, _store, null, null, true, 1, 1, 10, 10, null, null, 2, 40, 500)).Message);
        Assert.Contains("outside", Assert.Throws<McpException>(() => ZoomTools.Build(hand, _store, null, null, true, 500, 1, 10, 10, 0, 500, 2, 40, 500)).Message);

        //Fit (0) is fine.
        Assert.Null(ZoomTools.Build(take, _store, "export", null, true, null, null, null, null, null, null, 0, 40, 500).Add[0].ZoomLevel);
    }

    #endregion

    #region Helpers

    private string SaveShotList(IReadOnlyList<AnchoredEdit> edits)
    {
        _store.Save(List());
        var folder = _store.FolderOf("zoom-demo");
        new ShotEdits(edits).Save(folder);
        return folder;
    }

    private static Recording NewTake(ShotTake shots)
    {
        var take = NewRecording(halves: false);
        shots.Save(take.Folder);
        return Recording.Load(take.Folder)!;
    }

    /// <summary>
    /// 12 frames of 100 ms in the current store. With <paramref name="halves"/> every frame is red on the left and blue
    /// on the right; else each frame has its own gray.
    /// </summary>
    private static Recording NewRecording(bool halves)
    {
        var recording = new Recording(RecordingStore.FolderOf("Rec " + Guid.NewGuid().ToString("N")[..8])) { Width = Width, Height = Height };
        Directory.CreateDirectory(recording.Folder);

        for (var n = 0; n < 12; n++)
        {
            var pixels = new byte[Width * Height * 4];

            for (var y = 0; y < Height; y++)
            for (var x = 0; x < Width; x++)
            {
                var i = (y * Width + x) * 4;
                (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = halves
                    ? (x < Width / 2 ? ((byte)0, (byte)0, (byte)255, (byte)255) : ((byte)255, (byte)0, (byte)0, (byte)255))
                    : ((byte)(n * 20), (byte)(x + y), (byte)120, (byte)255);
            }

            var path = Path.Combine(recording.Folder, $"{n}.png");
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(Width, Height, 96, 96, PixelFormats.Bgra32, null, pixels, Width * 4)));

            using (var stream = File.Create(path))
                encoder.Save(stream);

            recording.Frames.Add(new RecordedFrame(path, 100) { Index = n });
        }

        recording.Save();
        return Recording.Load(recording.Folder)!;
    }

    private static uint[] Decode(byte[] png)
    {
        using var stream = new MemoryStream(png);
        BitmapSource source = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];

        if (source.Format != PixelFormats.Bgra32)
            source = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);

        var pixels = new uint[source.PixelWidth * source.PixelHeight];
        source.CopyPixels(pixels, source.PixelWidth * 4, 0);
        return pixels;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, true);
        }
        catch (IOException)
        {
        }
    }

    #endregion
}
