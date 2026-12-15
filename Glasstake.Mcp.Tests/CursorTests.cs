using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Glasstake.Capture;
using Glasstake.Core;
using Glasstake.Direct;
using Glasstake.Editing;
using Glasstake.Editing.Cursor;
using Glasstake.Editing.Shots;
using Glasstake.Editing.Style;
using Glasstake.Export;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using Xunit;

namespace Glasstake.Mcp.Tests;

/// <summary>
/// The presentable cursor (A4): its motion between clicks and along recorded tracks, frame splitting, the pixels it
/// draws (synthetic frames, no desktop), where its clicks come from, the export stage and the MCP tools.
/// </summary>
public sealed class CursorTests : IDisposable
{
    private const uint Screen = 0xFF3060A0;

    private readonly List<string> _folders = [];

    public void Dispose()
    {
        foreach (var folder in _folders.Where(Directory.Exists))
            Directory.Delete(folder, true);
    }

    [Fact]
    public void Easing_is_slow_at_both_ends_and_never_turns_back()
    {
        Assert.Equal(0, CursorMotion.EaseInOut(0));
        Assert.Equal(1, CursorMotion.EaseInOut(1));
        Assert.Equal(0.5, CursorMotion.EaseInOut(0.5), 9);
        Assert.True(CursorMotion.EaseInOut(0.1) < 0.1);
        Assert.True(CursorMotion.EaseInOut(0.9) > 0.9);
        Assert.Equal(0, CursorMotion.EaseInOut(-1));
        Assert.Equal(1, CursorMotion.EaseInOut(2));

        var values = Enumerable.Range(0, 101).Select(s => CursorMotion.EaseInOut(s / 100.0)).ToList();
        Assert.True(values.Zip(values.Skip(1)).All(a => a.Second >= a.First));
        Assert.True(CursorMotion.EaseOut(0.2) > 0.2);
    }

    [Fact]
    public void The_cursor_glides_to_each_click_and_arrives_when_it_clicks()
    {
        var motion = CursorMotion.FromClicks([new CursorPress(1000, 100, 50), new CursorPress(1300, 700, 400), new CursorPress(4000, 700, 400)], 800, 600, 50);

        //Rests in the middle of the frame until it leaves for the first click.
        Assert.Equal((400.0, 300.0), (motion.At(0).X, motion.At(0).Y));
        Assert.Equal((100.0, 50.0), (motion.At(1000).X, motion.At(1000).Y));
        Assert.Equal((700.0, 400.0), (motion.At(1300).X, motion.At(1300).Y));
        Assert.Equal((700.0, 400.0), (motion.At(2500).X, motion.At(2500).Y));
        Assert.True(motion.At(0).Visible);

        //The same place twice: no move. A short gap: it leaves after resting on the click, and still arrives on time.
        Assert.Equal(2, motion.Moves.Count);
        Assert.Equal(1000 + CursorMotion.DwellMs, motion.Moves[1].StartMs);
        Assert.Equal(1300, motion.Moves[1].EndMs);

        //Halfway through a move it is halfway there (the easing is symmetric).
        var first = motion.Moves[0];
        var middle = motion.At((first.StartMs + first.EndMs) / 2);
        Assert.InRange(middle.X, 220, 280);
        Assert.Equal(1000 - CursorMotion.MoveMs(Math.Sqrt(300 * 300 + 250 * 250), 50), first.StartMs);

        //Smoothing makes moves calmer; far moves take longer, within bounds.
        Assert.True(CursorMotion.MoveMs(500, 100) > CursorMotion.MoveMs(500, 0));
        Assert.True(CursorMotion.MoveMs(800, 50) > CursorMotion.MoveMs(50, 50));
        Assert.InRange(CursorMotion.MoveMs(100000, 100), 150, 1400);

        //Two clicks at once: the cursor jumps.
        var jump = CursorMotion.FromClicks([new CursorPress(500, 10, 10), new CursorPress(500, 90, 90)], 100, 100, 50);
        Assert.Equal((90.0, 90.0), (jump.At(500).X, jump.At(500).Y));
    }

    [Fact]
    public void A_click_presses_the_cursor_and_shows_its_effect_for_half_a_second()
    {
        var motion = CursorMotion.FromClicks([new CursorPress(1000, 100, 50)], 400, 200, 50);

        Assert.Empty(motion.At(999).Marks);
        Assert.Equal(1.0, motion.At(999).Press);

        var click = Assert.Single(motion.At(1000).Marks);
        Assert.Equal((100.0, 50.0, 0.0), (click.X, click.Y, click.Progress));
        Assert.True(motion.At(1000 + CursorMotion.PressMs / 2).Press < 0.85);
        Assert.Equal(0.5, Assert.Single(motion.At(1000 + CursorMotion.EffectMs / 2).Marks).Progress, 6);
        Assert.Empty(motion.At(1000 + CursorMotion.EffectMs).Marks);
        Assert.Equal(1.0, motion.At(1000 + CursorMotion.PressMs).Press, 6);

        //Busy while moving and while the effect plays; still afterwards.
        var busy = motion.Busy();
        Assert.Equal(motion.Moves[0].StartMs, busy[0].StartMs);
        Assert.Equal(1000 + CursorMotion.EffectMs, busy[^1].EndMs);
    }

    [Fact]
    public void Recorded_tracks_are_followed_smoothed_and_start_with_the_first_frame()
    {
        var track = new CursorTrack([new CursorSample(0, 10, 10), new CursorSample(15, 12, 10), new CursorSample(30, 14, 10), new CursorSample(1000, 200, 200)], [new CursorPress(1000, 200, 200)]);

        var raw = CursorMotion.FromTrack(track, 0);
        Assert.True(raw.Recorded);
        Assert.Equal(12, raw.At(15).X);
        Assert.Equal(14, raw.At(500).X);
        Assert.Equal(200, raw.At(1000).X, 9);
        Assert.Equal(200, raw.At(5000).X, 9);
        Assert.Single(raw.At(1000).Marks);

        var smooth = CursorMotion.FromTrack(track, 100);
        Assert.InRange(smooth.At(1000).X, 15, 199);

        var late = CursorMotion.FromTrack(new CursorTrack([new CursorSample(200, 5, 5)], []), 0);
        Assert.False(late.At(100).Visible);
        Assert.True(late.At(200).Visible);

        //The sampler starts before the first frame: the track is moved to recording time.
        var shifted = new CursorTrack([new CursorSample(-50, 1, 1), new CursorSample(-20, 2, 2), new CursorSample(40, 3, 3)], [new CursorPress(-10, 2, 2), new CursorPress(50, 3, 3)]).Shift(-30);
        Assert.Equal([new CursorSample(0, 2, 2), new CursorSample(10, 3, 3)], shifted.Samples);
        Assert.Equal([new CursorPress(20, 3, 3)], shifted.Clicks);

        Assert.Equal(2, CursorPresses.CountOf([new CursorPress(0, 5, 5)], 200, 6, 6, 500));
        Assert.Equal(1, CursorPresses.CountOf([new CursorPress(0, 5, 5)], 700, 6, 6, 500));
        Assert.Equal(1, CursorPresses.CountOf([new CursorPress(0, 5, 5)], 200, 30, 6, 500));
        Assert.Equal(1, CursorPresses.CountOf([new CursorPress(0, 5, 5, 2)], 100, 5, 5, 500));
    }

    [Fact]
    public void Frames_are_split_only_where_the_cursor_is_busy_and_keep_their_duration()
    {
        ExportFrame[] frames = [new("a", 500), new("b", 3000), new("c", 1), new("d", 0), new("e", 2500)];
        (int, int)[] busy = [(604, 1800), (4000, 4500)];

        var split = CursorFrames.Split(frames, busy, 33);

        Assert.Equal(frames.Sum(s => s.DelayMs), split.Sum(s => s.DelayMs));
        Assert.Equal("abcde", string.Concat(split.Select(s => s.Path).Distinct()));
        Assert.Contains(split, c => c.Path == "d" && c.DelayMs == 0);
        Assert.Equal(new ExportFrame("a", 500), split[0]);
        Assert.True(split.Count(c => c.Path == "b") > 30);
        Assert.All(split.Where(w => w.DelayMs > 0 && w.Path != "c"), piece => Assert.True(piece.DelayMs >= 16, $"{piece}"));

        //b: still until the move starts at 604, then pieces of 33 ms.
        Assert.Equal(new ExportFrame("b", 104), split[1]);
        Assert.Equal(new ExportFrame("b", 33), split[2]);

        Assert.Same(frames, CursorFrames.Split(frames, [], 33));
    }

    [Fact]
    public void Settings_are_checked_normalized_and_kept_in_a_file()
    {
        var settings = new CursorSettings(Scale: 2.004, ClickEffect: " Ring ", ClickColor: "ff0000").Validate();
        Assert.Equal(new CursorSettings(true, 2, 50, "ring", "#FF0000"), settings);

        Assert.Throws<ArgumentException>(() => new CursorSettings(Scale: 9).Validate());
        Assert.Throws<ArgumentException>(() => new CursorSettings(Scale: 0.5).Validate());
        Assert.Throws<ArgumentException>(() => new CursorSettings(Smoothing: 101).Validate());
        Assert.Throws<ArgumentException>(() => new CursorSettings(ClickEffect: "boom").Validate());
        Assert.Throws<ArgumentException>(() => new CursorSettings(ClickColor: "orange-ish").Validate());

        var folder = NewFolder();
        Assert.Null(CursorSettings.Load(folder));
        settings.Save(folder);
        Assert.Equal(settings, CursorSettings.Load(folder));
        Assert.Contains("\"clickEffect\": \"ring\"", File.ReadAllText(Path.Combine(folder, CursorSettings.FileName)));

        //A file written by hand with missing values gets the defaults; a broken one counts as none.
        File.WriteAllText(Path.Combine(folder, CursorSettings.FileName), "{ \"scale\": 3 }");
        Assert.Equal(CursorSettings.Default with { Scale = 3 }, CursorSettings.Load(folder));
        File.WriteAllText(Path.Combine(folder, CursorSettings.FileName), "{ \"scale\": 30 }");
        Assert.Null(CursorSettings.Load(folder));

        Assert.True(CursorSettings.Delete(folder));
        Assert.False(CursorSettings.Delete(folder));
    }

    [Fact]
    public void The_arrow_and_its_ripple_are_drawn_the_same_every_time()
    {
        const int width = 240, height = 160;
        var motion = CursorMotion.FromClicks([new CursorPress(100, 120, 80)], width, height, 50);
        var state = motion.At(100 + 120);
        var settings = CursorSettings.Default.Validate();

        var pixels = Flat(width, height);
        CursorDrawing.Paint(pixels, width, height, state, settings);

        Assert.All(pixels, pixel => Assert.Equal(0xFFu, pixel >> 24));
        //Body white below the tip, outline dark at the tip, the screen untouched far away.
        Assert.True(Red(pixels[(80 + 8) * width + 121]) > 220, pixels[(80 + 8) * width + 121].ToString("X8"));
        Assert.True(Red(pixels[80 * width + 120]) < 0x40, pixels[80 * width + 120].ToString("X8"));
        Assert.Equal(Screen, pixels[5 * width + 5]);

        //The ripple ring has the click color (#FFB020) mixed in; it grows from the click.
        var radius = (5 + 21 * CursorMotion.EaseOut(120.0 / CursorMotion.EffectMs)) * settings.Scale;
        var ring = pixels[80 * width + 120 + (int)Math.Round(radius)];
        Assert.True(Red(ring) > 0x90, ring.ToString("X8"));

        var again = Flat(width, height);
        CursorDrawing.Paint(again, width, height, state, settings);
        Assert.Equal(pixels, again);

        //No effect: only the arrow; ring: a ring of fixed size.
        var none = Flat(width, height);
        CursorDrawing.Paint(none, width, height, state, settings with { ClickEffect = CursorSettings.None });
        Assert.Equal(Screen, none[80 * width + 120 + (int)Math.Round(radius)]);

        var ringed = Flat(width, height);
        CursorDrawing.Paint(ringed, width, height, state, settings with { ClickEffect = CursorSettings.Ring });
        Assert.True(Red(ringed[80 * width + 120 - (int)Math.Round(13 * settings.Scale)]) > 0x90);

        //A bigger cursor covers more.
        var big = Flat(width, height);
        CursorDrawing.Paint(big, width, height, motion.At(0), settings with { Scale = 3 });
        var small = Flat(width, height);
        CursorDrawing.Paint(small, width, height, motion.At(0), settings with { Scale = 1 });
        Assert.True(big.Count(c => c != Screen) > 4 * small.Count(c => c != Screen));

        //Partly outside the frame: clipped, no exception.
        var edge = Flat(width, height);
        CursorDrawing.Paint(edge, width, height, new CursorState(true, width - 3, height - 3, 1, [new ClickMark(width - 3, height - 3, 0.2)]), settings with { Scale = 4 });
    }

    [Fact]
    public void A_take_gives_its_clicks_in_recording_time_also_after_a_cut()
    {
        var take = SaveRecording(200, 100, frames: 10);
        new ShotTake("cursor-test", DateTime.Now, new Box(0, 0, 200, 100),
        [
            new TakeStep("open", ShotAction.Launch, StepStatus.Done, 0, 100),
            new TakeStep("first", ShotAction.Click, StepStatus.Done, 100, 400, new Box(10, 10, 20, 10), Click: new TakeClick(20, 15, 250)),
            new TakeStep("type", ShotAction.Type, StepStatus.Done, 400, 500, new Box(50, 50, 40, 10)),
            //Filmed before clicks were recorded: the element's centre, before the settle pause.
            new TakeStep("old", ShotAction.Click, StepStatus.Done, 500, 900, new Box(100, 60, 40, 20)),
            new TakeStep("twice", ShotAction.DoubleClick, StepStatus.Done, 900, 1000, new Box(150, 20, 10, 10), Click: new TakeClick(155, 25, 950)),
            new TakeStep("failed", ShotAction.Click, StepStatus.Failed, 1000, 1000, new Box(1, 1, 2, 2), Click: new TakeClick(2, 2, 1000))
        ]).Save(take.Folder);

        Assert.Equal("clicks", CursorSource.KindOf(take));

        var clicks = CursorSource.ClicksOf(ShotTake.Load(take.Folder)!, take, take);
        Assert.Equal([new CursorPress(250, 20, 15), new CursorPress(700, 120, 70), new CursorPress(950, 155, 25), new CursorPress(1070, 155, 25, 2)], clicks);

        //An edit without the first 300 ms: the first click was cut, the others move 300 ms earlier.
        var edit = SaveRecording(200, 100, frames: 7, name: take.Id + " edit 1");
        ReviewFiles.WriteEdit(edit.Folder, new EditRecord(take.Id, take.Id, "trim", ["Trim"], Enumerable.Range(3, 7).Select(s => new SourceSpan(s * 100, s * 100 + 100)).ToList(), [], DateTime.Now));

        var motion = CursorSource.MotionFor(edit, 50);
        Assert.NotNull(motion);
        Assert.Equal([400, 650, 770], motion.Clicks.Select(s => s.Ms));
        Assert.Equal((120.0, 70.0), (motion.At(400).X, motion.At(400).Y));
    }

    [Fact]
    public void Exports_split_frames_and_draw_the_cursor_only_when_it_is_on()
    {
        var take = SaveRecording(200, 100, frames: 4, delay: 500);
        new ShotTake("cursor-export", DateTime.Now, new Box(0, 0, 200, 100), [new TakeStep("click", ShotAction.Click, StepStatus.Done, 0, 1500, new Box(90, 40, 20, 20), Click: new TakeClick(100, 50, 1000))]).Save(take.Folder);

        //No cursor.json: exported as filmed.
        var plain = RecordingExport.RequestFor(take, ExportFormat.Gif, Path.Combine(take.Folder, "plain.gif"));
        Assert.Equal(4, plain.Frames.Count);
        Assert.Null(plain.Painter);

        //This video's own settings (a take's shared settings live with its shot list).
        var location = CursorLocation.Of(take);
        Assert.Equal(take.Folder, location.OwnFolder);
        Assert.Equal("cursor-export", location.ShotList);
        new CursorSettings(Scale: 2).Save(take.Folder);
        Assert.True(location.HasOverride);

        var request = RecordingExport.RequestFor(take, ExportFormat.Gif, Path.Combine(take.Folder, "cursor.gif"));
        Assert.True(request.Frames.Count > 4);
        Assert.Equal(2000, request.Frames.Sum(s => s.DelayMs));
        Assert.Equal((200, 100), request.OutputSize);
        var timed = Assert.IsAssignableFrom<ITimedPainter>(request.Painter);

        var source = Flat(200, 100);
        var target = new uint[200 * 100];
        timed.Seek(1100);
        request.Painter!.Paint(source, 200, 100, target);
        Assert.NotEqual(source, target);
        Assert.Equal(Screen, target[0]);

        //The cursor is painted first: a look after it keeps the timing.
        var styled = RecordingExport.RequestFor(take, new ExportSettings(ExportFormat.Mp4), new VideoStyle("#FFFFFF", null, Padding: 10, CornerRadius: 0, Shadow: 0), Path.Combine(take.Folder, "styled.mp4"));
        Assert.Equal((220, 120), styled.OutputSize);
        Assert.IsAssignableFrom<ITimedPainter>(styled.Painter);

        //Switched off for this video: exported as filmed again.
        new CursorSettings(Enabled: false).Save(take.Folder);
        Assert.Null(RecordingExport.RequestFor(take, ExportFormat.Gif, Path.Combine(take.Folder, "off.gif")).Painter);

        new CursorSettings().Save(take.Folder);
        var output = Path.Combine(take.Folder, "cursor.gif");
        RecordingExport.ExportAsync(take, ExportFormat.Gif, output).GetAwaiter().GetResult();
        Assert.True(new GifBitmapDecoder(new Uri(output), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames.Count > 4);
    }

    [Fact]
    public void A_hand_recording_needs_its_cursor_track()
    {
        var recording = SaveRecording(120, 80, frames: 3);
        new CursorSettings().Save(recording.Folder);

        Assert.Null(CursorSource.KindOf(recording));
        Assert.Null(CursorStage.For(recording, Frames(recording)));
        Assert.Null(CursorLocation.Of(recording).OwnFolder);

        new CursorTrack([new CursorSample(0, 10, 10), new CursorSample(100, 60, 40)], [new CursorPress(120, 60, 40)]).Save(recording.Folder);

        Assert.Equal("track", CursorSource.KindOf(recording));
        var stage = CursorStage.For(recording, Frames(recording));
        Assert.NotNull(stage);
        Assert.True(stage.Motion.Recorded);
        Assert.Equal(recording.Duration, stage.Frames.Sum(s => s.DelayMs));

        var preview = CursorPreview.Render(recording, CursorLocation.Of(recording).Effective(), 400);
        Assert.NotNull(preview);
        Assert.True(preview.Value.Drawn);
        Assert.Equal(120 + CursorMotion.EffectMs / 4, preview.Value.TimeMs);
    }

    [Fact]
    public void The_tools_set_show_override_and_remove_the_cursor()
    {
        var recording = SaveRecording(120, 80, frames: 3);
        new CursorTrack([new CursorSample(0, 10, 10), new CursorSample(100, 60, 40)], [new CursorPress(120, 60, 40)]).Save(recording.Folder);
        var tools = new CursorTools(new RecordingSession(new NoCapture(), NullLogger<RecordingSession>.Instance));

        var none = tools.GetCursor(recording.Id).ToList();
        Assert.Contains("none.", ((TextContentBlock)none[0]).Text);
        Assert.Contains("recorded cursor path", ((TextContentBlock)none[0]).Text);
        Assert.IsType<ImageContentBlock>(none[1]);

        var set = tools.SetCursor(recording.Id, scale: 2, clickEffect: "RING").ToList();
        Assert.Contains("Cursor saved; every export draws it.", ((TextContentBlock)set[0]).Text);
        Assert.IsType<ImageContentBlock>(set[1]);
        Assert.Equal(new CursorSettings(Scale: 2, ClickEffect: "ring"), CursorSettings.Load(recording.Folder));

        tools.SetCursor(recording.Id, smoothing: 80, clickColor: "#00FF00");
        Assert.Equal(new CursorSettings(Scale: 2, Smoothing: 80, ClickEffect: "ring", ClickColor: "#00FF00"), CursorSettings.Load(recording.Folder));

        Assert.Throws<McpException>(() => tools.SetCursor(recording.Id, scale: 9));
        Assert.Throws<McpException>(() => tools.SetCursor(recording.Id, clickEffect: "boom"));
        Assert.Throws<McpException>(() => tools.GetCursor(recording.Id, previewWidth: 10));

        //An edit of the hand recording gets its own override; removing it falls back to the shared settings.
        var edit = SaveRecording(120, 80, frames: 3, name: recording.Id + " edit 1");
        ReviewFiles.WriteEdit(edit.Folder, new EditRecord(recording.Id, recording.Id, "trim", ["Trim"], Enumerable.Range(0, 3).Select(s => new SourceSpan(s * 100, s * 100 + 100)).ToList(), [], DateTime.Now));

        var own = tools.SetCursor(edit.Id, enabled: false, onlyThisVideo: true).ToList();
        Assert.Contains("for this video only", ((TextContentBlock)own[0]).Text);
        Assert.Equal(new CursorSettings(false, 2, 80, "ring", "#00FF00"), CursorSettings.Load(edit.Folder));
        Assert.False(CursorLocation.Of(edit).Effective()!.Enabled);
        Assert.Null(CursorStage.For(edit, Frames(edit)));

        tools.SetCursor(edit.Id, onlyThisVideo: true, remove: true);
        Assert.True(CursorLocation.Of(edit).Effective()!.Enabled);
        Assert.NotNull(CursorStage.For(edit, Frames(edit)));

        tools.SetCursor(recording.Id, remove: true);
        Assert.Null(CursorSettings.Load(recording.Folder));
    }

    private static uint[] Flat(int width, int height) => Enumerable.Repeat(Screen, width * height).ToArray();

    private static byte Red(uint pixel) => (byte)(pixel >> 16);

    private static List<ExportFrame> Frames(Recording recording) => recording.Frames.Select(s => new ExportFrame(s.Path, s.Delay)).ToList();

    private string NewFolder()
    {
        var folder = Path.GetFullPath(Path.Combine(TestFolders.Recordings, "..", "Cursor-" + Guid.NewGuid().ToString("N")[..8]));
        Directory.CreateDirectory(folder);
        _folders.Add(folder);
        return folder;
    }

    /// <summary>
    /// A recording of flat frames in the test recording folder.
    /// </summary>
    private Recording SaveRecording(int width, int height, int frames = 2, int delay = 100, string? name = null)
    {
        var folder = RecordingStore.FolderOf(name ?? "Cursor " + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(folder);
        _folders.Add(folder);

        var recording = new Recording(folder) { Width = width, Height = height };

        for (var i = 0; i < frames; i++)
        {
            var path = Path.Combine(folder, $"{i}.png");
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, Flat(width, height), width * 4)));

            using (var stream = File.Create(path))
                encoder.Save(stream);

            recording.Frames.Add(new RecordedFrame(path, delay) { Index = i });
        }

        recording.Save();
        return recording;
    }

    private sealed class NoCapture : ICaptureService
    {
        public bool IsRecording => false;

        public IReadOnlyList<CaptureTarget> ListTargets() => [];

        public Task StartAsync(CaptureOptions options, string folder, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public CaptureProgress? GetProgress() => null;

        public Task<CaptureResult> StopAsync() => throw new NotSupportedException();

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
