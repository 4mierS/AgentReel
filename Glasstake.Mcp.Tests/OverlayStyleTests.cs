using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Glasstake.Capture;
using Glasstake.Core;
using Glasstake.Direct;
using Glasstake.Editing;
using Glasstake.Editing.Shots;
using Glasstake.Editing.Style;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Glasstake.Mcp.Tests;

/// <summary>
/// A3: overlay style (captions, highlights, arrows, badges, fades) and brand templates. The model and JSON, the pixels
/// it draws on synthetic frames (no desktop), fades in the render plan, brands with per-video overrides, and the tools.
/// </summary>
public sealed class OverlayStyleTests : IDisposable
{
    private const int Width = 400;
    private const int Height = 200;

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "Glasstake.Mcp.Tests", "A3-" + Guid.NewGuid().ToString("N")[..8]);

    public OverlayStyleTests() => Directory.CreateDirectory(_folder);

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

    #region Model and JSON

    [Fact]
    public void An_edits_json_from_before_A3_loads_unchanged_and_saves_without_new_keys()
    {
        var old = """
        {
          "edits": [
            { "id": "caption", "kind": "caption", "at": { "stepId": "export", "offsetMs": 0 }, "text": "Click Export", "position": "top",
              "followElement": false, "padding": 6, "shape": "rectangle", "dimOutside": false, "fontSize": 30 },
            { "id": "button", "kind": "highlight", "at": { "stepId": "export", "offsetMs": 0 }, "position": "bottom",
              "followElement": true, "padding": 6, "shape": "ellipse", "dimOutside": true, "thickness": 4 }
          ]
        }
        """;

        var folder = Path.Combine(_folder, "old");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, ShotEdits.FileName), old);

        var edits = ShotEdits.Load(folder).Edits;

        Assert.Equal(2, edits.Count);
        Assert.All(edits, edit => Assert.Null(edit.Style));
        Assert.Equal(new AnchoredEdit("caption", AnchorKind.Caption, new StepAnchor("export"), "Click Export", CaptionPosition.Top, FontSize: 30), edits[0]);
        Assert.Equal(new OverlayStyle(FontSize: 30), edits[0].OwnStyle());
        Assert.Equal(new OverlayStyle(Thickness: 4), edits[1].OwnStyle());

        var copy = Path.Combine(_folder, "copy");
        new ShotEdits(edits).Save(copy);
        var saved = File.ReadAllText(Path.Combine(copy, ShotEdits.FileName));

        Assert.DoesNotContain("style", saved, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(edits, ShotEdits.Load(copy).Edits);
    }

    [Fact]
    public void Styled_edits_arrows_and_badges_round_trip_through_edits_json()
    {
        var style = new OverlayStyle("Arial", 28, "#000000", "#E6FFFFFF", CaptionBackdrop.Shadow, 0.25, 0.75, "#3B82F6", 5, 0.8, 300, 500);
        var edits = new ShotEdits(
        [
            new AnchoredEdit("c", AnchorKind.Caption, new StepAnchor("export"), "Hi", Style: style),
            new AnchoredEdit("a", AnchorKind.Arrow, new StepAnchor("export"), FollowElement: true, Style: new OverlayStyle(X: 0.1, Y: 0.9)),
            new AnchoredEdit("b", AnchorKind.Badge, new StepAnchor("save"), "2", Area: new Box(10, 20, 30, 40))
        ]);

        edits.Save(_folder);
        var json = File.ReadAllText(Path.Combine(_folder, ShotEdits.FileName));

        Assert.Equal(edits.Edits, ShotEdits.Load(_folder).Edits);
        Assert.Contains("\"kind\": \"arrow\"", json);
        Assert.Contains("\"kind\": \"badge\"", json);
        Assert.Contains("\"backdrop\": \"shadow\"", json);
        Assert.Contains("Arrow to the element of \"export\"", edits.Edits[1].Describe());
        Assert.Contains("Badge \"2\"", edits.Edits[2].Describe());
    }

    [Fact]
    public void A_style_is_validated_and_normalized()
    {
        var style = new OverlayStyle(Font: " Arial ", TextColor: "white", BoxColor: "#80ff0000", Color: "3b82f6").Validate()!;

        Assert.Equal("Arial", style.Font);
        Assert.Equal("#FFFFFF", style.TextColor);
        Assert.Equal("#80FF0000", style.BoxColor);
        Assert.Equal("#3B82F6", style.Color);
        Assert.Null(new OverlayStyle().Validate());

        Assert.Throws<ArgumentException>(() => new OverlayStyle(Color: "not a color").Validate());
        Assert.Throws<ArgumentException>(() => new OverlayStyle(Dim: 1.5).Validate());
        Assert.Throws<ArgumentException>(() => new OverlayStyle(X: -0.1).Validate());
        Assert.Throws<ArgumentException>(() => new OverlayStyle(FadeInMs: 6000).Validate());
        Assert.Throws<ArgumentException>(() => new OverlayStyle(FontSize: 0).Validate());
        Assert.Throws<ArgumentException>(() => new OverlayStyle(Font: "").Validate());
    }

    [Fact]
    public void An_overlays_own_style_wins_over_the_brand()
    {
        var own = new OverlayStyle(Color: "#00FF00", FadeInMs: 0);
        var brand = new OverlayStyle(Font: "Arial", Color: "#FF0000", FadeInMs: 400, FadeOutMs: 200);

        Assert.Equal(new OverlayStyle(Font: "Arial", Color: "#00FF00", FadeInMs: 0, FadeOutMs: 200), own.Over(brand));
        Assert.Equal(brand, OverlayStyle.Merge(null, brand));
        Assert.Null(OverlayStyle.Merge(null, null));

        //The sizes of older edits win over the style's.
        var edit = new AnchoredEdit("h", AnchorKind.Highlight, new StepAnchor("s"), Thickness: 7, Style: new OverlayStyle(Thickness: 2, Dim: 0.3));
        Assert.Equal(new OverlayStyle(Thickness: 7, Dim: 0.3), edit.OwnStyle());
    }

    [Fact]
    public void Fades_rise_and_fall_linearly_and_take_at_most_half_the_overlay()
    {
        Assert.Equal(0, OverlayStyle.Opacity(0, 1000, 0, 200, 200));
        Assert.Equal(0.5, OverlayStyle.Opacity(0, 1000, 100, 200, 200), 3);
        Assert.Equal(1, OverlayStyle.Opacity(0, 1000, 500, 200, 200));
        Assert.Equal(0.25, OverlayStyle.Opacity(0, 1000, 950, 200, 200), 3);
        Assert.Equal(1, OverlayStyle.Opacity(0, 1000, 10, 0, 0));

        //A 2 s fade on a 1 s caption: half up, half down.
        Assert.Equal(1, OverlayStyle.Opacity(0, 1000, 500, 2000, 2000), 3);
        Assert.Equal(0.5, OverlayStyle.Opacity(0, 1000, 250, 2000, 2000), 3);
    }

    #endregion

    #region Pixels

    [Fact]
    public void Edits_without_a_style_draw_exactly_as_before_A3()
    {
        var caption = new AnchoredOverlayItem(Guid.NewGuid(), 0, 100, new AnchoredEdit("c", AnchorKind.Caption, new StepAnchor("s"), "Click Export to save", CaptionPosition.Top, FontSize: 18), null);
        var highlight = new AnchoredOverlayItem(Guid.NewGuid(), 0, 100, new AnchoredEdit("h", AnchorKind.Highlight, new StepAnchor("s"), Shape: HighlightShape.Ellipse, DimOutside: true), new Rect(50, 40, 120, 60));
        var studioCaption = new CaptionItem(Guid.NewGuid(), 0, 100, "Hello there", CaptionPosition.Bottom);
        var studioHighlight = new HighlightItem(Guid.NewGuid(), 0, 100, new Rect(30, 30, 90, 50), HighlightShape.Rectangle, true);

        Assert.Equal(Render(Before.Caption("Click Export to save", CaptionPosition.Top, 18, CaptionItem.Foreground, CaptionItem.Background)), Render(caption.Drawing(Width, Height, null)));
        Assert.Equal(Render(Before.Highlight(new Rect(50, 40, 120, 60), HighlightShape.Ellipse, HighlightItem.Color, HighlightItem.Thickness(Height), true)), Render(highlight.Drawing(Width, Height, null)));
        Assert.Equal(Render(Before.Caption("Hello there", CaptionPosition.Bottom, null, CaptionItem.Foreground, CaptionItem.Background)), Render(studioCaption.Drawing(Width, Height)));
        Assert.Equal(Render(Before.Highlight(new Rect(30, 30, 90, 50), HighlightShape.Rectangle, HighlightItem.Color, HighlightItem.Thickness(Height), true)), Render(studioHighlight.Drawing(Width, Height)));

        //The old signatures draw the same, too.
        Assert.Equal(Render(Before.Caption("Old", CaptionPosition.Center, 20, Colors.Yellow, Colors.Blue)), Render(Overlay.Caption("Old", CaptionPosition.Center, 20, Colors.Yellow, Colors.Blue)));
    }

    [Fact]
    public void A_caption_goes_where_x_and_y_put_it_with_its_colors()
    {
        var style = new OverlayStyle(BoxColor: "#0000FF", X: 0.25, Y: 0.3);
        var pixels = Render(Overlay.Caption("Here", CaptionPosition.Bottom, style));
        var box = Overlay.CaptionBounds("Here", CaptionPosition.Bottom, style, Width, Height);

        Assert.Equal(0.25 * Width, box.X + box.Width / 2, 1);
        Assert.Equal(0.3 * Height, box.Y + box.Height / 2, 1);
        Assert.Equal(0xFF0000FFu, At(pixels, (int)box.X + 3, (int)(box.Y + box.Height / 2)));

        //Nothing at the bottom, where the position alone would put it.
        Assert.Equal(0xFF000000u, At(pixels, Width / 2, Height - 15));

        //Kept inside the frame at the edges.
        var corner = Overlay.CaptionBounds("A longer caption", CaptionPosition.Bottom, new OverlayStyle(X: 1, Y: 1), Width, Height);
        Assert.True(corner.Right <= Width + 0.01 && corner.Bottom <= Height + 0.01);
    }

    [Fact]
    public void A_caption_can_drop_its_box_for_a_shadow_or_nothing()
    {
        var white = Render(Overlay.Caption("Shadow", CaptionPosition.Center, new OverlayStyle(TextColor: "#FF0000", Backdrop: CaptionBackdrop.Shadow)), 0xFFFFFFFF);
        var none = Render(Overlay.Caption("Nothing", CaptionPosition.Center, new OverlayStyle(TextColor: "#FF0000", Backdrop: CaptionBackdrop.None)), 0xFFFFFFFF);
        var boxed = Render(Overlay.Caption("Shadow", CaptionPosition.Center, new OverlayStyle(TextColor: "#FF0000")), 0xFFFFFFFF);

        //Gray (shadow) pixels: some with a shadow, none without one; the default box darkens a whole block.
        Assert.Contains(white, IsGray);
        Assert.DoesNotContain(none, IsGray);
        Assert.Contains(none, p => p == 0xFFFF0000u || ((p >> 16) & 0xFF) > 200 && (p & 0xFF) < 200);
        Assert.True(boxed.Count(IsDark) > white.Count(IsDark) * 2);

        static bool IsGray(uint p) => (p & 0xFF) is > 60 and < 240 && Math.Abs((int)((p >> 16) & 0xFF) - (int)(p & 0xFF)) < 8;
        static bool IsDark(uint p) => ((p >> 16) & 0xFF) + ((p >> 8) & 0xFF) + (p & 0xFF) < 300;
    }

    [Fact]
    public void Highlights_take_their_color_thickness_and_dim_strength()
    {
        var strong = Render(new HighlightItem(Guid.Empty, 0, 1, new Rect(100, 50, 100, 60), HighlightShape.Rectangle, true, new OverlayStyle(Color: "#00FF00", Thickness: 6, Dim: 0.8)).Drawing(Width, Height), 0xFFFFFFFF);
        var light = Render(new HighlightItem(Guid.Empty, 0, 1, new Rect(100, 50, 100, 60), HighlightShape.Rectangle, true, new OverlayStyle(Dim: 0.2)).Drawing(Width, Height), 0xFFFFFFFF);

        Assert.Equal(0xFF00FF00u, At(strong, 100, 80));
        Assert.Equal(0xFF00FF00u, At(strong, 102, 80));
        Assert.True(Gray(At(strong, 10, 10)) < 70, $"{At(strong, 10, 10):X8}");
        Assert.True(Gray(At(light, 10, 10)) > 190, $"{At(light, 10, 10):X8}");
        Assert.Equal(0xFFFFFFFFu, At(strong, 150, 80));
    }

    [Fact]
    public void An_arrow_points_at_its_target_and_stops_outside_it()
    {
        var target = new Rect(250, 100, 60, 40);
        var pixels = Render(Overlay.Arrow(new Point(40, 30), target, Colors.Red, 5));
        var (tail, tip) = Overlay.ArrowLine(new Point(40, 30), target, 5, Width, Height);

        Assert.Equal(new Point(40, 30), tail);
        Assert.False(target.Contains(tip));
        Assert.True((tip - new Point(280, 120)).Length < (tail - new Point(280, 120)).Length);

        //Red along the shaft and at the head, black inside the target.
        var shaft = tail + (tip - tail) * 0.4;
        var head = tip - (tip - tail) / (tip - tail).Length * 7;
        Assert.True(Red(At(pixels, (int)shaft.X, (int)shaft.Y)) > 200);
        Assert.True(Red(At(pixels, (int)head.X, (int)head.Y)) > 200);
        Assert.Equal(0xFF000000u, At(pixels, 280, 120));

        //Without a tail it starts beside the target, toward the middle, inside the frame.
        var auto = Overlay.DefaultTail(target, Width, Height);
        Assert.True(auto.X < target.X && auto.Y < target.Y);
        Assert.InRange(auto.X, 0, Width);
    }

    [Fact]
    public void A_badge_sits_on_the_top_left_corner_of_its_target()
    {
        var target = new Rect(200, 80, 80, 40);
        var pixels = Render(Overlay.Badge(target, "1", Color.FromRgb(0xE5, 0x48, 0x4D), 16));
        var circle = Overlay.BadgeBounds(target, 16, Width, Height);

        Assert.True(circle.Contains(target.TopLeft));
        Assert.Equal(0xFFE5484Du, At(pixels, (int)(circle.X + circle.Width * 0.22), (int)(circle.Y + circle.Height / 2)));
        Assert.Equal(0xFF000000u, At(pixels, (int)target.Right - 5, (int)target.Bottom - 5));

        //In a corner of the frame it stays inside.
        var edge = Overlay.BadgeBounds(new Rect(0, 0, 20, 20), 16, Width, Height);
        Assert.True(edge.X >= 0 && edge.Y >= 0);
    }

    [Fact]
    public void Brand_defaults_reach_anchored_edits_and_their_own_style_wins()
    {
        var area = new Rect(100, 50, 100, 60);
        var brand = new OverlayStyle(Color: "#00FF00", Thickness: 6);
        var plain = new AnchoredOverlayItem(Guid.Empty, 0, 1, new AnchoredEdit("h", AnchorKind.Highlight, new StepAnchor("s")), area);
        var own = new AnchoredOverlayItem(Guid.Empty, 0, 1, new AnchoredEdit("h", AnchorKind.Highlight, new StepAnchor("s"), Style: new OverlayStyle(Color: "#0000FF")), area);

        Assert.Equal(0xFF00FF00u, At(Render(plain.Drawing(Width, Height, brand)), 104, 80));
        Assert.Equal(0xFF0000FFu, At(Render(own.Drawing(Width, Height, brand)), 101, 80));

        //Redactions never take a style or a fade.
        var redaction = new AnchoredOverlayItem(Guid.Empty, 0, 1, new AnchoredEdit("r", AnchorKind.Redaction, new StepAnchor("s"), Style: new OverlayStyle(FadeInMs: 500)), area);
        Assert.Equal((0, 0), redaction.Fade(new OverlayStyle(FadeInMs: 400)));
    }

    #endregion

    #region Fades in the render plan

    [Fact]
    public void A_fading_overlay_gets_its_own_frames_with_rising_and_falling_opacity()
    {
        var clips = Clips.FromFrames([new RecordedFrame("a.png", 2000)]);
        var caption = new CaptionItem(Guid.NewGuid(), 0, 2000, "Fade", CaptionPosition.Bottom, new OverlayStyle(FadeInMs: 400, FadeOutMs: 400));
        var plan = EditDocument.Plan(clips, new EditState([], [caption]), Width, Height);

        //Split every 40 ms in both fades: 10 + 1 + 10 frames, still 2 s long.
        Assert.Equal(21, plan.Frames.Count);
        Assert.Equal(2000, plan.Frames.Sum(s => s.Delay));
        Assert.Equal(21, plan.Draws.Count);
        Assert.Contains(plan.Draws, d => d.First == 10 && d.Count == 1);

        //Drawn on a black frame: the first frame is fainter than the tenth, the middle is full.
        var first = Bright(plan.Draws.Single(s => s.First == 0).Draw);
        var tenth = Bright(plan.Draws.Single(s => s.First == 9).Draw);
        var middle = Bright(plan.Draws.Single(s => s.First == 10).Draw);
        Assert.True(first < tenth && tenth < middle, $"{first} {tenth} {middle}");

        //The brand's fade applies too; a redaction never fades.
        var brand = new OverlayStyle(FadeInMs: 200);
        Assert.Equal(1 + 5, EditDocument.Plan(clips, new EditState([], [caption with { Style = null }]), Width, Height, brand).Frames.Count);
        var redaction = new RedactionItem(Guid.NewGuid(), 0, 2000, new Rect(0, 0, 50, 50));
        Assert.Single(EditDocument.Plan(clips, new EditState([], [redaction]), Width, Height, brand).Frames);

        static long Bright(Action<DrawingContext, int, int> draw) => Render(draw).Sum(p => (long)(p & 0xFF));
    }

    [Fact]
    public void Overlays_without_a_fade_keep_the_plan_they_had()
    {
        var clips = Clips.FromFrames([new RecordedFrame("a.png", 1000), new RecordedFrame("b.png", 1000)]);
        var caption = new CaptionItem(Guid.NewGuid(), 500, 1500, "Same", CaptionPosition.Bottom);
        var plan = EditDocument.Plan(clips, new EditState([], [caption]), Width, Height);

        Assert.Equal([500, 500, 500, 500], plan.Frames.Select(s => s.Delay));
        Assert.Equal((1, 2), (plan.Draws.Single().First, plan.Draws.Single().Count));
    }

    #endregion

    #region Anchors and Studio edits

    private static ShotTake Take(int exportX) => new("invoice", DateTime.Now, new Box(0, 0, 640, 380),
    [
        new TakeStep("open", ShotAction.Launch, StepStatus.Done, 0, 500),
        new TakeStep("export", ShotAction.Click, StepStatus.Done, 500, 1500, new Box(exportX, 40, 90, 24)),
        new TakeStep("save", ShotAction.Click, StepStatus.Done, 1500, 2500, new Box(500, 300, 90, 24))
    ]);

    [Fact]
    public void Arrows_and_badges_follow_the_element_of_their_step_in_a_new_take()
    {
        var arrow = new AnchoredEdit("a", AnchorKind.Arrow, new StepAnchor("export"), FollowElement: true, Padding: 0, Style: new OverlayStyle(Color: "#00FF00"));
        var badge = new AnchoredEdit("b", AnchorKind.Badge, new StepAnchor("save"), "2", FollowElement: true, Padding: 0);
        var lost = new AnchoredEdit("x", AnchorKind.Arrow, new StepAnchor("export"));

        var v2 = Anchors.Resolve([arrow, badge, lost], Take(522), 2500, 640, 380, Take(12));

        Assert.Equal(new Rect(522, 40, 90, 24), v2.Placed[0].Area);
        Assert.Contains("moved +510, 0 px", v2.Placed[0].Note);
        Assert.Equal(new Rect(500, 300, 90, 24), v2.Placed[1].Area);
        Assert.Equal("x", Assert.Single(v2.Dropped).Edit.Id);

        //The styles stay with the edits in the state the reshoot renders.
        var state = Anchors.ToState(v2.Placed);
        var item = Assert.IsType<AnchoredOverlayItem>(state.Overlays[0]);
        Assert.Equal("#00FF00", item.OwnStyle?.Color);
        Assert.Equal("arrow", item.Kind);
    }

    [Fact]
    public void Studio_styles_arrows_and_badges_become_shot_list_edits()
    {
        var clock = new TakeClock(Take(12), Enumerable.Range(0, 25).Select(s => new RecordedFrame($"f{s}.png", 100)).ToList());
        var caption = new CaptionItem(Guid.NewGuid(), 500, 1500, "Export", CaptionPosition.Top, new OverlayStyle(FontSize: 30, X: 0.3, Y: 0.2, Backdrop: CaptionBackdrop.Shadow));
        var highlight = new HighlightItem(Guid.NewGuid(), 500, 1500, new Rect(6, 34, 102, 36), HighlightShape.Rectangle, true, new OverlayStyle(Thickness: 5, Dim: 0.7));
        var arrow = new ArrowItem(Guid.NewGuid(), 500, 1500, new Rect(6, 34, 102, 36), new OverlayStyle(X: 0.5, Y: 0.5));
        var badge = new BadgeItem(Guid.NewGuid(), 1500, 2500, new Rect(500, 300, 90, 24), "3");

        var state = new EditState([], [caption, highlight, arrow, badge])
        {
            Anchors = new Dictionary<Guid, OverlayAnchor>
            {
                [caption.Id] = new("export"),
                [highlight.Id] = new("export", FollowElement: true),
                [arrow.Id] = new("export", FollowElement: true),
                [badge.Id] = new("save")
            }.ToImmutableDictionary()
        };

        var edits = EditDocument.AnchoredEdits(state, clock);

        Assert.Equal([AnchorKind.Caption, AnchorKind.Highlight, AnchorKind.Arrow, AnchorKind.Badge], edits.Select(s => s.Kind));
        Assert.Equal(30, edits[0].FontSize);
        Assert.Equal(new OverlayStyle(Backdrop: CaptionBackdrop.Shadow, X: 0.3, Y: 0.2), edits[0].Style);
        Assert.Equal(5, edits[1].Thickness);
        Assert.Equal(0.7, edits[1].Style?.Dim);
        Assert.True(edits[2].FollowElement);
        Assert.Equal(new OverlayStyle(X: 0.5, Y: 0.5), edits[2].Style);
        Assert.Equal("3", edits[3].Text);
        Assert.Equal(new Box(500, 300, 90, 24), edits[3].Area);

        //Placed on the next build, they keep it.
        var v2 = Anchors.Resolve(edits, Take(522), 2500, 640, 380, Take(12));
        Assert.Equal(4, v2.Placed.Count);
        Assert.Equal(new Rect(516, 34, 102, 36), v2.Placed[2].Area);
    }

    #endregion

    #region Brands

    [Fact]
    public void A_brand_fills_what_a_video_does_not_set_and_the_video_keeps_only_its_own_values()
    {
        var docs = Path.Combine(_folder, "docs");
        var video = Path.Combine(docs, "videos", "invoice");
        Directory.CreateDirectory(video);

        var brand = new Brand("Acme", new VideoStyle("#111111", null, Padding: 20, CornerRadius: 4), new OverlayStyle(Font: "Arial", Color: "#00FF00"));
        Brands.Save(brand, "../../brand.json", video);
        Assert.True(File.Exists(Path.Combine(docs, "brand.json")));

        //The video takes the brand and changes one value.
        new VideoStyle("#111111", null, Padding: 64, CornerRadius: 4, Brand: "../../brand.json").Save(video);
        var json = File.ReadAllText(Path.Combine(video, VideoStyle.FileName));

        Assert.Contains("\"padding\": 64", json);
        Assert.DoesNotContain("background", json);
        Assert.Equal(new VideoStyle("#111111", null, Padding: 64, CornerRadius: 4, Brand: "../../brand.json"), VideoStyle.Load(video));

        //A change of the brand reaches the video, except what the video set itself.
        Brands.Save(brand with { Look = brand.Look! with { Background = "#222222", Padding = 10 } }, "../../brand.json", video);
        Assert.Equal(new VideoStyle("#222222", null, Padding: 64, CornerRadius: 4, Brand: "../../brand.json"), VideoStyle.Load(video));

        var location = new StyleLocation(video, null);
        Assert.Equal("#00FF00", location.Brand()?.Overlays?.Color);

        //Switching the look off keeps the brand for the overlays.
        Assert.True(location.Delete());
        Assert.Null(location.Load());
        Assert.Equal("../../brand.json", VideoStyle.BrandOf(video));
        Assert.Equal("Arial", location.Brand()?.Overlays?.Font);

        //Back on: it starts from the brand's look.
        Assert.Equal(new VideoStyle("#222222", null, Padding: 10, CornerRadius: 4, Brand: "../../brand.json"), location.NewStyle());
    }

    [Fact]
    public void The_default_brand_applies_to_every_video_unless_it_names_none()
    {
        var previous = Environment.GetEnvironmentVariable("GLASSTAKE_BRANDS");
        Environment.SetEnvironmentVariable("GLASSTAKE_BRANDS", Path.Combine(_folder, "brands"));

        try
        {
            var video = Path.Combine(_folder, "video");
            Directory.CreateDirectory(video);
            var location = new StyleLocation(video, null);

            Assert.Null(location.Brand());
            Assert.Equal(VideoStyle.Default, location.NewStyle());

            Brands.Save(new Brand("House", new VideoStyle("#123456", null), new OverlayStyle(Color: "#ABCDEF")), Brands.DefaultName);
            Assert.Equal([Brands.DefaultName], Brands.List());

            //No style.json: the overlays get the default brand, the look stays off until it is switched on.
            Assert.Equal("#ABCDEF", location.Brand()?.Overlays?.Color);
            Assert.Null(location.Load());
            Assert.Equal(new VideoStyle("#123456", null, Brand: Brands.DefaultName), location.NewStyle());

            location.UseBrand(Brands.NoneName);
            Assert.Null(location.Brand());
            Assert.Null(location.Load());

            Assert.Throws<ArgumentException>(() => Brands.PathOf("bad/name"));
            Assert.Throws<ArgumentException>(() => Brands.Save(new Brand(), Brands.NoneName));
        }
        finally
        {
            Environment.SetEnvironmentVariable("GLASSTAKE_BRANDS", previous);
        }
    }

    [Fact]
    public void A_broken_brand_counts_as_none()
    {
        var video = Path.Combine(_folder, "broken");
        Directory.CreateDirectory(video);
        File.WriteAllText(Path.Combine(_folder, "broken.json"), "{ not json");
        File.WriteAllText(Path.Combine(video, VideoStyle.FileName), """{ "brand": "../broken.json", "padding": 30 }""");

        Assert.Null(new StyleLocation(video, null).Brand());
        Assert.Equal(VideoStyle.Default with { Padding = 30, Brand = "../broken.json" }, VideoStyle.Load(video));
    }

    #endregion

    #region Tools

    [Fact]
    public async Task The_tools_draw_arrows_badges_and_fading_styled_captions_as_new_recordings()
    {
        using var store = TestFolders.OwnStore();
        var session = new RecordingSession(new NoCapture(), NullLogger<RecordingSession>.Instance);
        var tools = new EditTools(session);
        var source = SaveRecording();

        var arrow = await tools.AddArrow(x: 250, y: 100, width: 60, height: 40, fromX: 0.1, fromY: 0.15, recordingId: source.Id, color: "#00FF00", thickness: 5);
        var badge = await tools.AddBadge("7", x: 200, y: 80, width: 80, height: 40, recordingId: source.Id, color: "#0000FF", fontSize: 16);
        var caption = await tools.AddCaption("Faded", recordingId: source.Id, backgroundColor: "#FF0000", x: 0.5, y: 0.5, fadeInMs: 400);

        Assert.Equal(2, arrow.Frames);
        Assert.True(Green(Pixels(arrow, 0), 40 + 2, 30 + 2) > 200);

        var circle = Overlay.BadgeBounds(new Rect(200, 80, 80, 40), 16, Width, Height);
        Assert.Equal(0xFF0000FFu, At(Pixels(badge, 0), (int)(circle.X + circle.Width * 0.22), (int)(circle.Y + circle.Height / 2)));

        //The fade split the first frame: more frames, the same length, a faint start.
        Assert.True(caption.Frames > 2);
        Assert.Equal(source.Frames.Sum(s => s.Delay), caption.DurationMs);
        var box = Overlay.CaptionBounds("Faded", CaptionPosition.Bottom, new OverlayStyle(X: 0.5, Y: 0.5), Width, Height);
        var (x, y) = ((int)box.X + 2, (int)(box.Y + box.Height / 2));
        Assert.True(Red(At(Pixels(caption, 0), x, y)) < 60, $"{At(Pixels(caption, 0), x, y):X8}");
        Assert.True(Red(At(Pixels(caption, caption.Frames - 1), x, y)) > 240);

        await Assert.ThrowsAsync<ModelContextProtocol.McpException>(() => tools.AddBadge("1234", x: 1, y: 1, width: 5, height: 5, recordingId: source.Id));
        await Assert.ThrowsAsync<ModelContextProtocol.McpException>(() => tools.AddArrow(x: 1, y: 1, width: 5, height: 5, fromX: 0.5, recordingId: source.Id));
        await Assert.ThrowsAsync<ModelContextProtocol.McpException>(() => tools.AddCaption("Bad", recordingId: source.Id, backdrop: "cloud"));
    }

    [Fact]
    public void Set_style_edits_a_brand_and_names_it_for_the_video()
    {
        var previous = Environment.GetEnvironmentVariable("GLASSTAKE_BRANDS");
        Environment.SetEnvironmentVariable("GLASSTAKE_BRANDS", Path.Combine(_folder, "brands"));
        using var store = TestFolders.OwnStore();

        try
        {
            var tools = new StyleTools(new RecordingSession(new NoCapture(), NullLogger<RecordingSession>.Instance));
            var source = SaveRecording();

            tools.SetStyle(recordingId: source.Id, editBrand: "acme", background: "ocean", padding: 30, captionFont: "Arial", accentColor: "#00FF00", fadeInMs: 300).ToList();

            var acme = Brands.Load("acme")!;
            Assert.Equal(new VideoStyle("#0EA5E9", "#2563EB", Padding: 30), acme.Look);
            Assert.Equal(new OverlayStyle(Font: "Arial", Color: "#00FF00", FadeInMs: 300), acme.Overlays);

            //Overlay values without a brand are refused (one overlay takes them on its own tool).
            Assert.Throws<ModelContextProtocol.McpException>(() => tools.SetStyle(recordingId: source.Id, accentColor: "#FF0000").ToList());
            Assert.Throws<ModelContextProtocol.McpException>(() => tools.SetStyle(recordingId: source.Id, brand: "missing").ToList());

            //Without a look the video only names the brand; with a look value it starts from the brand's look.
            var text = string.Join("\n", tools.SetStyle(recordingId: source.Id, brand: "acme").OfType<ModelContextProtocol.Protocol.TextContentBlock>().Select(s => s.Text));
            Assert.Contains("Brand \"acme\"", text);
            Assert.Null(StyleLocation.Of(source).Load());
            Assert.Equal("#00FF00", StyleLocation.OverlaysOf(source)?.Color);

            tools.SetStyle(recordingId: source.Id, brand: "acme", cornerRadius: 0).ToList();
            Assert.Equal(new VideoStyle("#0EA5E9", "#2563EB", Padding: 30, CornerRadius: 0, Brand: "acme"), StyleLocation.Of(source).Load());

            tools.SetStyle(editBrand: "acme", recordingId: source.Id, remove: true).ToList();
            Assert.Null(Brands.Load("acme"));
        }
        finally
        {
            Environment.SetEnvironmentVariable("GLASSTAKE_BRANDS", previous);
        }
    }

    private Recording SaveRecording()
    {
        var folder = RecordingStore.FolderOf("A3 " + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(folder);
        var recording = new Recording(folder) { Width = Width, Height = Height };

        for (var i = 0; i < 2; i++)
        {
            var path = Path.Combine(folder, $"{i}.png");
            Save(path, Enumerable.Repeat(0xFF000000u, Width * Height).ToArray());
            recording.Frames.Add(new RecordedFrame(path, 1000) { Index = i });
        }

        recording.Save();
        return recording;
    }

    private static uint[] Pixels(RecordingInfo info, int frame)
    {
        var recording = Recording.Load(info.Folder) ?? throw new InvalidOperationException("No recording at " + info.Folder);
        return Read(recording.Frames[frame].Path);
    }

    #endregion

    #region Helpers

    /// <summary>
    /// <paramref name="draw"/> on a flat frame of <paramref name="background"/>, as Bgra32 pixels.
    /// </summary>
    private static uint[] Render(Action<DrawingContext, int, int> draw, uint background = 0xFF000000)
    {
        var path = Path.Combine(Path.GetTempPath(), "Glasstake.Mcp.Tests", "a3-" + Guid.NewGuid().ToString("N") + ".png");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        try
        {
            Save(path, Enumerable.Repeat(background, Width * Height).ToArray());
            Overlay.Apply([path], draw);
            return Read(path);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static void Save(string path, uint[] pixels)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(Width, Height, 96, 96, PixelFormats.Bgra32, null, pixels, Width * 4)));

        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    private static uint[] Read(string path)
    {
        var decoder = new PngBitmapDecoder(new MemoryStream(File.ReadAllBytes(path)), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var bitmap = new FormatConvertedBitmap(decoder.Frames[0], PixelFormats.Bgra32, null, 0);
        var pixels = new uint[bitmap.PixelWidth * bitmap.PixelHeight];
        bitmap.CopyPixels(pixels, bitmap.PixelWidth * 4, 0);
        return pixels;
    }

    private static uint At(uint[] pixels, int x, int y) => pixels[y * Width + x];

    private static int Red(uint pixel) => (int)((pixel >> 16) & 0xFF);

    private static int Green(uint[] pixels, int x, int y) => (int)((At(pixels, x, y) >> 8) & 0xFF);

    private static int Gray(uint pixel) => (int)(((pixel >> 16) & 0xFF) + ((pixel >> 8) & 0xFF) + (pixel & 0xFF)) / 3;

    private sealed class NoCapture : ICaptureService
    {
        public bool IsRecording => false;

        public IReadOnlyList<CaptureTarget> ListTargets() => [];

        public Task StartAsync(CaptureOptions options, string folder, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public CaptureProgress? GetProgress() => null;

        public Task<CaptureResult> StopAsync() => throw new NotSupportedException();

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    /// <summary>
    /// The caption and highlight drawing as it was before A3 (commit e0bf4ab), to prove old edits draw the same pixels.
    /// </summary>
    private static class Before
    {
        public static Action<DrawingContext, int, int> Caption(string text, CaptionPosition position, double? fontSize, Color foreground, Color background) => (context, width, height) =>
        {
            var size = fontSize ?? Math.Max(12, height / 22.0);
            var margin = Math.Max(8, height / 30.0);
            var padding = size * 0.4;
            var typeface = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

            var formatted = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, size, Brush(foreground), 1)
            {
                MaxTextWidth = Math.Max(1, width - 2 * (margin + padding)),
                TextAlignment = TextAlignment.Center
            };

            var boxWidth = formatted.Width + 2 * padding;
            var boxHeight = formatted.Height + 2 * padding;
            var top = position switch
            {
                CaptionPosition.Top => margin,
                CaptionPosition.Center => (height - boxHeight) / 2,
                _ => height - margin - boxHeight
            };

            context.DrawRoundedRectangle(Brush(background), null, new Rect((width - boxWidth) / 2, top, boxWidth, boxHeight), padding / 2, padding / 2);
            context.DrawText(formatted, new Point((width - formatted.MaxTextWidth) / 2, top + padding));
        };

        public static Action<DrawingContext, int, int> Highlight(Rect bounds, HighlightShape shape, Color color, double thickness, bool dimOutside) => (context, width, height) =>
        {
            Geometry geometry = shape == HighlightShape.Ellipse ? new EllipseGeometry(bounds) : new RectangleGeometry(bounds);

            if (dimOutside)
                context.DrawGeometry(Brush(Color.FromArgb(128, 0, 0, 0)), null, new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(new Rect(0, 0, width, height)), geometry));

            if (thickness > 0)
                context.DrawGeometry(null, new Pen(Brush(color), thickness), geometry);
        };

        private static SolidColorBrush Brush(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }
    }

    #endregion
}
