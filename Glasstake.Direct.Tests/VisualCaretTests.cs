using System.IO;
using Glasstake.Direct.Visual;
using Xunit;

namespace Glasstake.Direct.Tests;

/// <summary>
/// The blinking text caret (V2, dogfood F39): two frames of the same screen differ by a 1–2 px wide vertical line in
/// the focused text field. Synthetic frames; the caret and focused field a real run records with each step frame are
/// given by hand.
/// </summary>
public sealed class VisualCaretTests : IDisposable
{
    private const int Width = 320;
    private const int Height = 200;

    /// <summary>
    /// The password field: frame pixels, like a real run records it.
    /// </summary>
    private static readonly Box Field = new(60, 80, 200, 24);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "glasstake-caret-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, true);
    }

    /// <summary>
    /// A window with a title bar, a label and a password field with <paramref name="bullets"/> dots; the caret
    /// (<paramref name="caretWidth"/> px wide, 15 px tall) right after the dots when <paramref name="caretOn"/>.
    /// </summary>
    private static Picture Window(int bullets, bool caretOn, int caretWidth = 1, Action<Picture>? change = null)
    {
        var frame = Picture.Filled(Width, Height, 243, 243, 243);
        frame.Fill(0, 0, Width, 20, 32, 32, 36);
        frame.Fill(60, 50, 90, 10, 60, 60, 60);

        //Field: border and white inside.
        frame.Fill(Field.X, Field.Y, Field.Width, Field.Height, 120, 120, 120);
        frame.Fill(Field.X + 1, Field.Y + 1, Field.Width - 2, Field.Height - 2, 255, 255, 255);

        for (var b = 0; b < bullets; b++)
            frame.Fill(CaretX(b) + 2, 89, 6, 6, 30, 30, 30);

        if (caretOn)
            frame.Fill(CaretX(bullets), 84, caretWidth, 15, 0, 0, 0);

        change?.Invoke(frame);
        return frame;
    }

    private static int CaretX(int bullets) => Field.X + 8 + bullets * 10;

    private static Box CaretBox(int bullets, int width = 1) => new(CaretX(bullets), 84, width, 15);

    private static StepFrame Frame(Box? caret = null, Box? focus = null) =>
        new("password", "password.png", Width, Height, 0) { Caret = caret, TextFocus = focus };

    [Fact]
    public void A_blinking_caret_alone_is_a_change_without_the_caret_filter()
    {
        //What F39 saw: a 1×15 px line at the password field, far above the 3 % threshold of its 16×16 area.
        var result = VisualDrift.Compare(Window(6, true), Window(6, false), new VisualOptions { IgnoreCaret = false }, "password", Frame(CaretBox(6), Field), Frame(CaretBox(6), Field));

        Assert.Equal(VisualStatus.Changed, result.Status);
        var region = Assert.Single(result.Regions);
        Assert.Equal(1, region.Width);
        Assert.Equal(15, region.Height);
    }

    [Fact]
    public void The_recorded_caret_is_masked_in_both_frames()
    {
        var result = VisualDrift.Compare(Window(6, true), Window(6, false), new VisualOptions(), "password", Frame(CaretBox(6)), Frame(CaretBox(6)));

        Assert.Equal(VisualStatus.Unchanged, result.Status);
        Assert.Equal(0, result.ChangedPixels);
        var area = Assert.Single(result.Masked);
        Assert.Equal(TextCaret.MaskName, area.Mask);
        Assert.Equal(new Box(CaretX(6) - 1, 83, 4, 17), area.After);
        Assert.Empty(result.MaskWarnings);
    }

    [Fact]
    public void A_caret_recorded_by_only_one_frame_is_still_masked()
    {
        //A baseline taken before V2 has no caret; this run's frame recorded it at the same place.
        var result = VisualDrift.Compare(Window(6, false), Window(6, true), new VisualOptions(), "password", Frame(), Frame(CaretBox(6)));

        Assert.Equal(VisualStatus.Unchanged, result.Status);
        var area = Assert.Single(result.Masked);
        Assert.Null(area.Before);
        Assert.NotNull(area.After);
    }

    [Fact]
    public void Without_a_win32_caret_a_thin_line_in_the_focused_field_is_caret_noise()
    {
        //Only the focused field is recorded (an app that draws its own caret); a 2 px caret at 200 % scaling.
        var result = VisualDrift.Compare(Window(6, true, 2), Window(6, false), new VisualOptions(), "password", Frame(), Frame(focus: Field));

        Assert.Equal(VisualStatus.Unchanged, result.Status);
        Assert.Equal(0, result.ChangedPixels);
        var area = Assert.Single(result.Masked);
        Assert.Equal(TextCaret.MaskName, area.Mask);
        Assert.Equal(CaretBox(6, 2), area.Before);
    }

    [Fact]
    public void A_thin_line_outside_the_focused_field_is_a_change()
    {
        //A new 1 px separator next to the label, not in the field.
        var after = Window(6, false, change: f => f.Fill(170, 46, 1, 15, 0, 0, 0));

        var result = VisualDrift.Compare(Window(6, false), after, new VisualOptions(), "password", Frame(focus: Field), Frame(focus: Field));

        Assert.Equal(VisualStatus.Changed, result.Status);
        Assert.Empty(result.Masked);
    }

    [Fact]
    public void A_thin_line_without_any_recorded_focus_is_a_change()
    {
        //No blanket "ignore 1 px lines": without a caret or a focused field nothing is filtered.
        var result = VisualDrift.Compare(Window(6, true), Window(6, false), new VisualOptions(), "password", Frame(), Frame());

        Assert.Equal(VisualStatus.Changed, result.Status);
    }

    [Fact]
    public void A_wider_line_in_the_field_is_a_change()
    {
        var result = VisualDrift.Compare(Window(6, true, 3), Window(6, false), new VisualOptions(), "password", Frame(focus: Field), Frame(focus: Field));

        Assert.Equal(VisualStatus.Changed, result.Status);
    }

    [Fact]
    public void A_short_mark_in_the_field_is_not_taken_for_the_caret()
    {
        //A 2×5 px tick (an "i" dot, a new underline segment) is no text line tall.
        var after = Window(6, false, change: f => f.Fill(200, 90, 2, 5, 0, 0, 0));

        var result = VisualDrift.Compare(Window(6, false), after, new VisualOptions(), "password", Frame(focus: Field), Frame(focus: Field));

        Assert.Equal(VisualStatus.Changed, result.Status);
    }

    [Fact]
    public void Real_text_changes_in_the_field_still_count_when_the_caret_moved()
    {
        //One more dot: the caret moved by 10 px, both carets are masked, the new dot is a change.
        var result = VisualDrift.Compare(Window(6, true), Window(7, true), new VisualOptions(), "password",
            Frame(CaretBox(6), Field), Frame(CaretBox(7), Field));

        Assert.Equal(VisualStatus.Changed, result.Status);
        var area = Assert.Single(result.Masked);
        Assert.Equal(TextCaret.MaskName, area.Mask);
        Assert.NotEqual(area.Before, area.After);
    }

    [Fact]
    public void A_line_that_touches_a_real_change_stays_a_change()
    {
        //A new glyph right next to the caret: one group of changed pixels, wider than a caret.
        var after = Window(6, true, change: f => f.Fill(CaretX(6) + 1, 86, 6, 10, 30, 30, 30));

        var result = VisualDrift.Compare(Window(6, false), after, new VisualOptions(), "password", Frame(focus: Field), Frame(focus: Field));

        Assert.Equal(VisualStatus.Changed, result.Status);
    }

    [Fact]
    public void Remove_noise_clears_only_caret_lines()
    {
        const int w = 40, h = 40;
        var changed = new bool[w * h];

        void Line(int x, int y, int width, int height)
        {
            for (var yy = y; yy < y + height; yy++)
            for (var xx = x; xx < x + width; xx++)
                changed[yy * w + xx] = true;
        }

        Line(10, 5, 1, 14);   //caret
        Line(20, 5, 2, 14);   //2 px caret
        Line(30, 5, 3, 14);   //too wide
        Line(10, 25, 1, 3);   //too short

        var (lines, pixels) = TextCaret.RemoveNoise(changed, w, h, [new Box(0, 0, 40, 40)]);

        Assert.Equal([new Box(10, 5, 1, 14), new Box(20, 5, 2, 14)], lines.OrderBy(o => o.X));
        Assert.Equal(14 + 28, pixels);
        Assert.False(changed[10 * w + 10]);
        Assert.True(changed[10 * w + 30]);
        Assert.True(changed[26 * w + 10]);
    }

    [Fact]
    public void Old_steps_json_without_caret_loads_and_new_fields_load()
    {
        var steps = Path.Combine(_root, StepFrames.FolderName);
        Directory.CreateDirectory(steps);
        File.WriteAllText(Path.Combine(steps, StepFrames.IndexFile), """
            [
              { "stepId": "open", "file": "open.png", "width": 320, "height": 200, "timeMs": 10 },
              { "stepId": "password", "file": "password.png", "width": 320, "height": 200, "timeMs": 20,
                "caret": { "x": 128, "y": 84, "width": 1, "height": 15 }, "textFocus": { "x": 60, "y": 80, "width": 200, "height": 24 } }
            ]
            """);

        var frames = StepFrames.Load(_root);

        Assert.Null(frames["open"]!.Caret);
        Assert.Null(frames["open"]!.TextFocus);
        Assert.Equal(new Box(128, 84, 1, 15), frames["password"]!.Caret);
        Assert.Equal(Field, frames["password"]!.TextFocus);
    }

    /// <summary>
    /// The frame hook's record reaches steps.json (saving a PNG needs WPF: Windows CI).
    /// </summary>
    [Fact]
    public void Step_frames_save_the_caret_and_the_focused_field()
    {
        var frames = new StepFrames(_root);
        frames.Add("password", Window(6, true), 20, new FrameRecord([], CaretBox(6), Field));
        frames.Add("open", Window(0, false), 10, new FrameRecord([], null, null));

        var json = File.ReadAllText(Path.Combine(frames.Folder, StepFrames.IndexFile));
        Assert.Contains("\"caret\"", json);
        Assert.Contains("\"textFocus\"", json);

        var loaded = StepFrames.Load(_root);
        Assert.Equal(CaretBox(6), loaded["password"]!.Caret);
        Assert.Equal(Field, loaded["password"]!.TextFocus);
        Assert.Null(loaded["password"]!.Elements);
        Assert.Null(loaded["open"]!.Caret);

        //Check over two runs: the baseline shows the caret, this run does not.
        var run = Path.Combine(_root, "run");
        new StepFrames(run).Add("password", Window(6, false), 20, new FrameRecord([], CaretBox(6), Field));
        var report = VisualDrift.Check(_root, run, stepIds: ["password"]);

        Assert.Equal(VisualStatus.Unchanged, report["password"]!.Status);
        Assert.Contains(report["password"]!.Masked!, m => m.Mask == TextCaret.MaskName);
    }
}

/// <summary>
/// The caret on a real text box: the WPF sample's customer field, typed into by the player (which leaves the focus and
/// a blinking caret in it). Two runs take their frames at random blink phases; the step must look unchanged.
/// </summary>
[Collection("Desktop")]
public class VisualCaretSampleAppTests
{
    private static readonly string SampleApp = Path.Combine(AppContext.BaseDirectory, "Glasstake.Direct.SampleApp.exe");

    private static ShotList Customer() => new()
    {
        Name = "caret",
        App = new AppTarget(SampleApp, null, "Glasstake Sample"),
        Steps =
        [
            new ShotStep("open", ShotAction.Launch),
            new ShotStep("customer", ShotAction.Type, new Locator("CustomerBox", ControlType: "Edit"), "Acme Corp")
        ]
    };

    [DesktopFact]
    public async Task A_typed_text_box_records_its_focus_and_looks_unchanged_against_itself()
    {
        var folder = Path.Combine(Path.GetTempPath(), "glasstake-caret-app-" + Guid.NewGuid().ToString("N"));
        var baseline = Path.Combine(folder, "baseline");
        var current = Path.Combine(folder, "run");

        try
        {
            foreach (var target in new[] { baseline, current })
            {
                Directory.CreateDirectory(target);
                var run = await new ShotPlayer(new ShotRunOptions { StepDelayMs = 200, StepFramesFolder = target }).RunAsync(Customer());
                Assert.True(run.Succeeded, string.Join("\n", run.Steps.Select(s => $"{s.StepId}: {s.Status} {s.Error}")));
            }

            //The focused text box is recorded in frame pixels, inside the frame.
            var frame = StepFrames.Load(current)["customer"];
            Assert.NotNull(frame);
            Assert.NotNull(frame!.TextFocus);
            var focus = frame.TextFocus!.Value;
            Assert.InRange(focus.X, 0, frame.Width);
            Assert.InRange(focus.Y, 0, frame.Height);
            Assert.InRange(focus.Width, 100, frame.Width);
            Assert.InRange(focus.Height, 10, 60);

            //If the window thread has a Win32 caret, it lies in the text box.
            if (frame.Caret is { } caret)
            {
                Assert.InRange(caret.X, focus.X - 2, focus.X + focus.Width + 2);
                Assert.InRange(caret.Y, focus.Y - 2, focus.Y + focus.Height + 2);
            }

            var report = VisualDrift.Check(baseline, current, stepIds: ["open", "customer"]);
            Assert.True(report["customer"]!.Status == VisualStatus.Unchanged, report["customer"]!.Note);
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, true);
        }
    }
}
