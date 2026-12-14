using System.Globalization;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Glasstake.Core;
using Glasstake.Direct;
using Glasstake.Editing;
using Glasstake.Editing.Guides;
using Glasstake.Editing.Privacy;
using Glasstake.Editing.Shots;
using ModelContextProtocol;
using Xunit;
using DirectBox = Glasstake.Direct.Box;
using PrivacyBox = Glasstake.Editing.Privacy.Box;

namespace Glasstake.Mcp.Tests;

/// <summary>
/// The text guide of a filmed shot list, from a synthetic take (no app, no capture, no desktop): Markdown structure,
/// screenshots, stable output, captions and the privacy check.
/// </summary>
public sealed class GuideExportTests : IDisposable
{
    private const int Width = 320;
    private const int Height = 200;
    private const int FrameMs = 100;

    private readonly string _folder = Path.Combine(TestFolders.Recordings, "Guide-" + Guid.NewGuid().ToString("N")[..8]);

    public GuideExportTests() => Directory.CreateDirectory(_folder);

    private static ShotList Invoice() => new()
    {
        Name = "invoice-export",
        Description = "Export an invoice as PDF.",
        App = new AppTarget(@"C:\Apps\Invoices.exe", WindowTitle: "Invoices"),
        Steps =
        [
            new ShotStep("open", ShotAction.Launch, Caption: "Open Invoices"),
            new ShotStep("customer", ShotAction.Type, new Locator("CustomerBox", ControlType: "Edit"), "Acme Corp"),
            new ShotStep("wait", ShotAction.Pause, Ms: 300),
            new ShotStep("export", ShotAction.Click, new Locator("ExportButton", "Export…", "Button"), Caption: "Click Export"),
            new ShotStep("refresh", ShotAction.Click, new Locator("RefreshButton", ControlType: "Button")),
            new ShotStep("close", ShotAction.Close)
        ]
    };

    //Frames of 100 ms, frame n filled with gray level 10 * n: the color tells which frame a screenshot shows.
    //open 0-500, customer 500-1000 (box at 40, 30), wait 1000-1300, export 1300-2000 (button at 200, 150),
    //refresh failed (missing), close not filmed.
    private static ShotTake Take() => new("invoice-export", new DateTime(2026, 12, 13), new DirectBox(0, 0, Width, Height),
    [
        new TakeStep("open", ShotAction.Launch, StepStatus.Done, 0, 500),
        new TakeStep("customer", ShotAction.Type, StepStatus.Done, 500, 1000, new DirectBox(40, 30, 120, 20)),
        new TakeStep("wait", ShotAction.Pause, StepStatus.Done, 1000, 1300),
        new TakeStep("export", ShotAction.Click, StepStatus.Done, 1300, 2000, new DirectBox(200, 150, 80, 24), Caption: "Click Export"),
        new TakeStep("refresh", ShotAction.Click, StepStatus.Failed, 2000, 2000, Drift: Drift.Missing, Error: "Button #RefreshButton was not found."),
        new TakeStep("close", ShotAction.Close, StepStatus.Done, 2000, 2000)
    ]);

    private List<RecordedFrame> Frames()
    {
        var folder = Path.Combine(_folder, "take");
        Directory.CreateDirectory(folder);

        return Enumerable.Range(0, 20).Select(n => new RecordedFrame(WriteFrame(folder, n), FrameMs) { Index = n }).ToList();
    }

    private static GuideSource Source(List<RecordedFrame> frames, ShotEdits? edits = null) => new(Invoice(), Take(), frames, null, edits ?? ShotEdits.Empty);

    /// <summary>
    /// The fixture's take has a failed step (refresh): the layout tests force the guide (F1), which only adds the
    /// warning on top. <see cref="A_take_with_failed_steps_gives_no_guide_unless_forced"/> checks the refusal.
    /// </summary>
    private static Task<GuideResult> Export(GuideSource source, string folder, GuideOptions? options = null, GuidePrivacy? privacy = null) =>
        GuideExport.ExportAsync(source, folder, (options ?? new GuideOptions()) with { AllowFailed = true }, privacy);

    private static GuidePrivacy Clean() => new(Scanner: (frames, _) => Task.FromResult(new PrivacyScan([], frames.Count, frames.Count, "en-US", TimeSpan.Zero)));

    [Fact]
    public async Task The_guide_has_a_title_one_section_per_step_and_a_screenshot_per_filmed_step()
    {
        var output = Path.Combine(_folder, "out");
        var result = await Export(Source(Frames()), output, privacy: Clean());
        var markdown = File.ReadAllText(Path.Combine(output, "guide.md"));

        //Pause and close without a caption are left out; the missing step stays, without a picture.
        Assert.Equal(["open", "customer", "export", "refresh"], result.Guide.Steps.Select(s => s.StepId));
        Assert.Equal(["images/01-open.png", "images/02-customer.png", "images/03-export.png"], result.Images);
        Assert.Equal(3, Directory.GetFiles(Path.Combine(output, "images")).Length);

        Assert.StartsWith("<!-- Made by Glasstake from the shot list \"invoice-export\".", markdown);
        //Forced from a take with a failed step: the warning sits between the title and step 1.
        Assert.Contains("\n# Export an invoice as PDF.\n\n> **Warning: this guide is incomplete.**", markdown);
        Assert.Contains("> Fix the shot list and film it again before publishing this guide.\n\n## 1.", markdown);
        Assert.Contains("\n## 1. Open Invoices\n\nStart the app\n\n![Start the app](images/01-open.png)\n", markdown);
        Assert.Contains("\n## 2. Type “Acme Corp” into ", markdown);
        Assert.Contains("\n## 3. Click Export\n\nClick the “Export…” button\n\n![Click the “Export…” button](images/03-export.png)\n", markdown);
        Assert.Contains("\n## 4. Click ", markdown);
        Assert.Contains("<!-- no screenshot: the step did not play in this take (failed) -->", markdown);
        Assert.DoesNotContain("2026", markdown);
        Assert.DoesNotContain("\r", markdown);
        Assert.EndsWith("<!-- no screenshot: the step did not play in this take (failed) -->\n", markdown);
        Assert.Null(result.PrivacyWarning);
    }

    [Fact]
    public async Task Clicks_show_the_frame_before_the_click_and_other_steps_their_result()
    {
        var output = Path.Combine(_folder, "out");
        await Export(Source(Frames()), output, new GuideOptions(Highlight: false), Clean());

        //open ends at 500: frame 4. customer (type) ends at 1000: frame 9. export (click) starts at 1300: frame 13.
        Assert.Equal(Gray(4), Pixel(output, "images/01-open.png", 5, 5));
        Assert.Equal(Gray(9), Pixel(output, "images/02-customer.png", 5, 5));
        Assert.Equal(Gray(13), Pixel(output, "images/03-export.png", 5, 5));
    }

    [Fact]
    public async Task The_steps_element_gets_a_highlight_box_around_it()
    {
        var output = Path.Combine(_folder, "out");
        await Export(Source(Frames()), output, privacy: Clean());

        //Export button at 200, 150, 80x24, padding 6, outline 2 px outside: the box starts at 192, 142.
        Assert.Equal(HighlightItem.Color, Pixel(output, "images/03-export.png", 193, 160));
        Assert.Equal(HighlightItem.Color, Pixel(output, "images/03-export.png", 240, 143));
        //Inside the box the picture is untouched.
        Assert.Equal(Gray(13), Pixel(output, "images/03-export.png", 240, 160));
        //A launch step has no element.
        Assert.Equal(Gray(4), Pixel(output, "images/01-open.png", 193, 160));
    }

    [Fact]
    public async Task Exporting_the_same_take_twice_gives_identical_files_and_changes_nothing()
    {
        var frames = Frames();
        var first = Path.Combine(_folder, "first");
        var second = Path.Combine(_folder, "second");

        var one = await Export(Source(frames), first, privacy: Clean());
        var two = await Export(Source(frames), second, privacy: Clean());

        Assert.Equal(Files(first), Files(second));
        Assert.Equal(4, one.Changed.Count);
        Assert.Equal(4, two.Changed.Count);

        //Again into the same folder: nothing is written.
        var again = await Export(Source(frames), first, privacy: Clean());

        Assert.Empty(again.Changed);
        Assert.Empty(again.Removed);
        Assert.Equal(Files(second), Files(first));
    }

    [Fact]
    public async Task A_new_take_only_changes_the_steps_that_look_different()
    {
        var frames = Frames();
        var output = Path.Combine(_folder, "out");
        await Export(Source(frames), output, privacy: Clean());

        //The re-shoot: export's frame (13) now looks different, nothing else.
        var reshot = frames.Select(s => new RecordedFrame(s.Path, s.Delay) { Index = s.Index }).ToList();
        reshot[13] = new RecordedFrame(WriteFrame(Path.Combine(_folder, "take"), 13, 250), FrameMs) { Index = 13 };

        var result = await Export(Source(reshot), output, privacy: Clean());

        Assert.Equal(["images/03-export.png"], result.Changed);
    }

    [Fact]
    public async Task Screenshots_of_steps_that_are_gone_are_removed_and_other_files_stay()
    {
        var output = Path.Combine(_folder, "out");
        Directory.CreateDirectory(Path.Combine(output, "images"));
        File.WriteAllText(Path.Combine(output, "images", "07-old-step.png"), "old");
        File.WriteAllText(Path.Combine(output, "images", "logo.png"), "mine");

        var result = await Export(Source(Frames()), output, privacy: Clean());

        Assert.Equal(["images/07-old-step.png"], result.Removed);
        Assert.True(File.Exists(Path.Combine(output, "images", "logo.png")));
    }

    [Fact]
    public async Task Anchored_captions_override_the_shot_lists_and_replace_mode_drops_the_action_text()
    {
        var edits = new ShotEdits(
        [
            new AnchoredEdit("c1", AnchorKind.Caption, new StepAnchor("export"), "Open the export dialog"),
            new AnchoredEdit("c2", AnchorKind.Caption, new StepAnchor("customer"), "Pick the customer"),
            new AnchoredEdit("h1", AnchorKind.Highlight, new StepAnchor("open"), FollowElement: true)
        ]);

        var complement = Guide.Plan(Invoice(), Take(), edits);
        var export = complement.Steps.Single(s => s.StepId == "export");

        Assert.Equal("Open the export dialog", export.Heading);
        Assert.Equal("Click the “Export…” button", export.Body);
        Assert.Equal("Pick the customer", complement.Steps.Single(s => s.StepId == "customer").Heading);
        //No caption anywhere: the action text is the heading, nothing below it.
        Assert.Null(complement.Steps.Single(s => s.StepId == "refresh").Body);

        var replace = Guide.Plan(Invoice(), Take(), edits, new GuideOptions(Captions: GuideCaptions.Replace));

        Assert.All(replace.Steps, step => Assert.Null(step.Body));
        Assert.Equal("Open the export dialog", replace.Steps.Single(s => s.StepId == "export").Heading);

        var output = Path.Combine(_folder, "out");
        await Export(Source(Frames(), edits), output, privacy: Clean());

        Assert.Contains("\n## 3. Open the export dialog\n\nClick the “Export…” button\n", File.ReadAllText(Path.Combine(output, "guide.md")));
    }

    [Fact]
    public void A_caption_on_a_pause_keeps_it_and_the_title_prefers_option_then_goal()
    {
        var list = Invoice();
        list = list.WithSteps(list.Steps.Select(s => s.Id == "wait" ? s with { Caption = "Wait for the list to load" } : s).ToList());

        var guide = Guide.Plan(list, Take(), ShotEdits.Empty, draftGoal: "Show how to export an invoice");

        Assert.Contains(guide.Steps, s => s.StepId == "wait");
        Assert.Equal("Show how to export an invoice", guide.Title);
        Assert.Equal("Export an invoice as PDF.", guide.Intro);
        Assert.Equal("Mine", Guide.Plan(list, Take(), ShotEdits.Empty, new GuideOptions(Title: "Mine"), "Goal").Title);
    }

    [Fact]
    public void Step_texts_follow_the_culture_and_captions_stay_as_written()
    {
        var guide = Guide.Plan(Invoice(), Take(), ShotEdits.Empty, new GuideOptions(CultureInfo.GetCultureInfo("de")));

        Assert.Equal("Click Export", guide.Steps.Single(s => s.StepId == "export").Heading);
        Assert.NotEqual("Click the “Export…” button", guide.Steps.Single(s => s.StepId == "export").Body);
        Assert.Null(GuideTools.Culture("en"));
        Assert.Equal("de", GuideTools.Culture("DE")!.Name);
        Assert.Throws<McpException>(() => GuideTools.Culture("fr"));
    }

    [Fact]
    public async Task A_step_cut_from_a_version_has_no_screenshot()
    {
        //A version of the take that cut export (1300-2000): frames 0-12 only.
        var frames = Frames().Take(13).ToList();
        var sources = frames.Select(s => new SourceSpan(s.Index * FrameMs, (s.Index + 1) * FrameMs)).ToList();
        var source = new GuideSource(Invoice(), Take(), frames, sources, ShotEdits.Empty);

        var result = await Export(source, Path.Combine(_folder, "out"), privacy: Clean());
        var export = result.Guide.Steps.Single(s => s.StepId == "export");

        Assert.Null(export.Image);
        Assert.Equal("no screenshot: the step was cut from this recording", export.Note);
        Assert.Equal(2, result.Images.Count);
    }

    [Fact]
    public async Task Private_data_in_a_screenshot_is_covered_and_reported()
    {
        var token = new PrivacyBox(20, 60, 100, 16);
        var scanned = new List<string>();

        var privacy = new GuidePrivacy(Scanner: (frames, _) =>
        {
            scanned.AddRange(frames.Select(s => s.Path));

            //An API key in the second screenshot (customer), an email (low) in the first.
            var key = new PrivacyFinding("p1", PrivacyKind.ApiKey, PrivacySeverity.High, "sk-…9f", 1000, 2000, token, [new FrameRegion(1, token)]);
            var mail = new PrivacyFinding("p2", PrivacyKind.Email, PrivacySeverity.Low, "a…@…com", 0, 1000, token, [new FrameRegion(0, token)]);
            return Task.FromResult(new PrivacyScan([key, mail], frames.Count, frames.Count, "en-US", TimeSpan.Zero));
        });

        var output = Path.Combine(_folder, "out");
        var result = await Export(Source(Frames()), output, privacy: privacy);

        Assert.Equal(3, scanned.Count);
        Assert.All(scanned, path => Assert.False(File.Exists(path)));

        var redacted = Assert.Single(result.Redacted);
        Assert.Equal(("customer", "images/02-customer.png", PrivacyKind.ApiKey), (redacted.StepId, redacted.Image, redacted.Kind));
        Assert.Equal(Color.FromRgb(0x24, 0x26, 0x2B), Pixel(output, "images/02-customer.png", 60, 68));
        //The low finding stays visible and is listed, but is no warning.
        Assert.Equal(PrivacyKind.Email, Assert.Single(result.Open).Kind);
        Assert.Equal(Gray(4), Pixel(output, "images/01-open.png", 60, 68));
        Assert.Null(result.PrivacyWarning);

        //Redaction off: the key stays and the result warns.
        var kept = await Export(Source(Frames()), Path.Combine(_folder, "kept"), privacy: privacy with { Redact = false });

        Assert.Empty(kept.Redacted);
        Assert.Contains("API key sk-…9f in images/02-customer.png", kept.PrivacyWarning);
        Assert.Equal(Gray(9), Pixel(Path.Combine(_folder, "kept"), "images/02-customer.png", 60, 68));
    }

    [Fact]
    public async Task A_guide_that_was_not_scanned_warns()
    {
        var result = await Export(Source(Frames()), Path.Combine(_folder, "out"), privacy: new GuidePrivacy(Scan: false));

        Assert.Contains("not scanned", result.PrivacyWarning);

        var failing = new GuidePrivacy(Scanner: (_, _) => throw new InvalidOperationException("No OCR language is installed."));
        var failed = await Export(Source(Frames()), Path.Combine(_folder, "failed"), privacy: failing);

        Assert.Contains("No OCR language is installed.", failed.PrivacyWarning);
    }

    [Fact]
    public async Task A_take_with_failed_steps_gives_no_guide_unless_forced()
    {
        var output = Path.Combine(_folder, "refused");
        var refused = await Assert.ThrowsAsync<FailedTakeException>(() => GuideExport.ExportAsync(Source(Frames()), output, privacy: Clean()));

        Assert.Contains("No guide was written", refused.Message);
        Assert.Contains("step \"refresh\" failed: Button #RefreshButton was not found.", refused.Message);
        Assert.Contains("--allow-failed", refused.Message);
        Assert.Equal(["step \"refresh\" failed: Button #RefreshButton was not found."], refused.Steps);
        Assert.False(File.Exists(Path.Combine(output, "guide.md")));

        //Forced: written, with a visible warning that names the step, and the marker publish looks for.
        var forced = await GuideExport.ExportAsync(Source(Frames()), output, new GuideOptions(AllowFailed: true), Clean());
        var markdown = File.ReadAllText(forced.Path);

        Assert.Equal(["refresh"], forced.Guide.Failure!.StepIds);
        Assert.Contains("> **Warning: this guide is incomplete.**", markdown);
        Assert.Contains("> - " + Guide.Escape("step \"refresh\" failed: Button #RefreshButton was not found.") + "\n", markdown);
        Assert.Contains("\n" + Guide.FailedTakeMarker + "refresh -->\n", markdown);
        Assert.Equal(Guide.FailedTakeMarker, Glasstake.Publish.PublishPlanner.FailedTakeMarker);
        Assert.Equal(["refresh"], Glasstake.Publish.PublishPlanner.FailedSteps(markdown));

        //Exported twice: identical (the warning has no date either).
        var again = await GuideExport.ExportAsync(Source(Frames()), output, new GuideOptions(AllowFailed: true), Clean());
        Assert.Empty(again.Changed);
    }

    [Fact]
    public void A_good_take_has_no_warning_and_no_marker()
    {
        var take = Take() with { Steps = Take().Steps.Select(s => s.StepId == "refresh" ? s with { Status = StepStatus.Done, Error = null, Drift = null } : s).ToList() };

        Assert.False(take.Failed);
        var guide = Guide.Plan(Invoice(), take, ShotEdits.Empty);
        var markdown = Guide.ToMarkdown(guide);

        Assert.Null(guide.Failure);
        Assert.DoesNotContain("Warning", markdown);
        Assert.Null(Glasstake.Publish.PublishPlanner.FailedSteps(markdown));
    }

    [Fact]
    public void Markdown_escapes_text_and_file_names_are_safe()
    {
        Assert.Equal("Click \\*Save\\* \\[now\\]", Guide.Escape("Click *Save* [now]"));
        Assert.Equal("\\# not a heading", Guide.Escape("# not a heading"));
        Assert.Equal("1\\. not a list", Guide.Escape("1. not a list"));
        Assert.Equal("two lines", Guide.Escape("two\r\nlines"));
        Assert.Equal("save-as-pdf", Guide.FileSafe("Save as/PDF"));
        Assert.Equal("step", Guide.FileSafe("…"));
    }

    [Fact]
    public void Pngs_are_written_without_metadata_and_read_back_the_same()
    {
        var pixels = new GuidePixels(3, 2, new byte[3 * 2 * 4]);
        pixels.Fill(0, 0, 3, 2, Color.FromRgb(10, 20, 30));
        pixels.Fill(1, 1, 1, 1, Color.FromRgb(200, 100, 50));

        var png = GuidePng.Encode(pixels);
        var path = Path.Combine(_folder, "small.png");
        File.WriteAllBytes(path, png);

        var back = GuidePixels.Load(path);

        Assert.Equal(png, GuidePng.Encode(pixels.Copy()));
        Assert.Equal(Color.FromRgb(200, 100, 50), back.At(1, 1));
        Assert.Equal(Color.FromRgb(10, 20, 30), back.At(2, 0));
        //Signature, IHDR, IDAT, IEND: no text, time or color profile chunks.
        Assert.Equal("IHDR"u8.ToArray(), png[12..16]);
        Assert.Equal("IDAT"u8.ToArray(), png[37..41]);
        Assert.Equal("IEND"u8.ToArray(), png[^8..^4]);
        Assert.Equal(8 + 25 + 12 + System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(33, 4)) + 12, png.Length);
    }

    private static Color Gray(int frame) => Color.FromRgb((byte)(frame * 10), (byte)(frame * 10), (byte)(frame * 10));

    private static Color Pixel(string folder, string image, int x, int y) => GuidePixels.Load(Path.Combine(folder, image)).At(x, y);

    private static Dictionary<string, string> Files(string folder) =>
        Directory.GetFiles(folder, "*", SearchOption.AllDirectories)
            .ToDictionary(k => Path.GetRelativePath(folder, k).Replace('\\', '/'), v => Convert.ToHexString(File.ReadAllBytes(v)));

    private static string WriteFrame(string folder, int index, int? level = null)
    {
        var value = (byte)(level ?? index * 10);
        var pixels = new byte[Width * Height * 4];

        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = value;
            pixels[i + 1] = value;
            pixels[i + 2] = value;
            pixels[i + 3] = 255;
        }

        var path = Path.Combine(folder, $"{index}-{value}.png");
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(Width, Height, 96, 96, PixelFormats.Bgra32, null, pixels, Width * 4)));

        using (var stream = File.Create(path))
            encoder.Save(stream);

        return path;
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
}
