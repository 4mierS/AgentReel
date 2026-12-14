using System.IO;
using System.Text.Json;
using Glasstake.Direct.Registry;
using Glasstake.Direct.Visual;
using Xunit;

namespace Glasstake.Direct.Tests;

/// <summary>
/// Element masks (V1): masks that name a locator and follow their element when the layout moves. Synthetic frames and
/// recorded element bounds, no desktop and no app: the bounds a real run would record with each step frame are given
/// by hand.
/// </summary>
public sealed class VisualElementMaskTests : IDisposable
{
    private const int Width = 240;
    private const int Height = 160;

    private static readonly Locator Dates = new(AutomationId: "dates", ControlType: "Text");

    private readonly string _root = Path.Combine(Path.GetTempPath(), "glasstake-masks-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, true);
    }

    /// <summary>
    /// A window with a title bar, an icon, and a "date" (dark digit bars) at <paramref name="dateX"/>,
    /// <paramref name="dateY"/> whose digits depend on <paramref name="day"/>.
    /// </summary>
    private static Picture Window(int dateX, int dateY, int day, Action<Picture>? change = null)
    {
        var frame = Picture.Filled(Width, Height, 243, 243, 243);
        frame.Fill(0, 0, Width, 20, 32, 32, 36);
        frame.Fill(12, 30, 16, 16, 0, 120, 215);

        for (var digit = 0; digit < 6; digit++)
            frame.Fill(dateX + digit * 8, dateY + (day + digit) % 3 * 2, 5, 8, 30, 30, 30);

        change?.Invoke(frame);
        return frame;
    }

    private static Box DateBox(int x, int y) => new(x, y, 48, 14);

    private static StepFrame Frame(params MaskElement[] elements) =>
        new("list", "list.png", Width, Height, 0) { Elements = elements.Length == 0 ? null : elements };

    private static VisualOptions Options(params VisualMask[] masks) => new() { Masks = masks };

    private static readonly VisualMask DateMask = VisualMask.Of(Dates, padding: 2);

    [Fact]
    public void ElementMaskFollowsAMovedElement()
    {
        //The date moved down by 40 px (a new row above it) and shows another day.
        var before = Window(100, 60, 1);
        var after = Window(100, 100, 2);

        //A pixel mask where the date was in the baseline cannot follow it.
        Assert.Equal(VisualStatus.Changed, VisualDrift.Compare(before, after, Options(new VisualMask(98, 58, 52, 18)), "list").Status);

        var result = VisualDrift.Compare(before, after, Options(DateMask), "list",
            Frame(new MaskElement(DateMask.Key, DateBox(100, 60))), Frame(new MaskElement(DateMask.Key, DateBox(100, 100))));

        Assert.Equal(VisualStatus.Unchanged, result.Status);
        Assert.Empty(result.MaskWarnings);
        var area = Assert.Single(result.Masked);
        Assert.Equal(DateMask.Key, area.Mask);
        Assert.Equal(new Box(98, 58, 52, 18), area.Before);
        Assert.Equal(new Box(98, 98, 52, 18), area.After);
    }

    [Fact]
    public void ElementMaskStillSeesChangesElsewhere()
    {
        var before = Window(100, 60, 1);
        var after = Window(100, 100, 2, f => f.Fill(12, 30, 16, 16, 200, 60, 40));

        var result = VisualDrift.Compare(before, after, Options(DateMask), "list",
            Frame(new MaskElement(DateMask.Key, DateBox(100, 60))), Frame(new MaskElement(DateMask.Key, DateBox(100, 100))));

        Assert.Equal(VisualStatus.Changed, result.Status);
        var region = Assert.Single(result.Regions);
        Assert.InRange(region.X, 10, 14);
        Assert.InRange(region.Y, 28, 32);
    }

    [Fact]
    public void ElementMissingInThisRunIsMaskedWhereItWasAndWarned()
    {
        //The element is gone in this run (not found), and its old place shows something else.
        var before = Window(100, 60, 1);
        var after = Window(100, 60, 1, f => f.Fill(100, 60, 48, 14, 243, 243, 243));

        var result = VisualDrift.Compare(before, after, Options(DateMask), "list",
            Frame(new MaskElement(DateMask.Key, DateBox(100, 60))), Frame(new MaskElement(DateMask.Key, null, "not found")));

        Assert.Equal(VisualStatus.Unchanged, result.Status);
        var warning = Assert.Single(result.MaskWarnings);
        Assert.Contains("not found in this run's frame", warning);
        Assert.Contains(DateMask.Key, warning);
        Assert.Null(Assert.Single(result.Masked).After);
    }

    [Fact]
    public void ElementMissingInBothFramesMasksNothing()
    {
        var before = Window(100, 60, 1);
        var after = Window(100, 60, 2);

        var result = VisualDrift.Compare(before, after, Options(DateMask), "list",
            Frame(new MaskElement(DateMask.Key, null, "not found")), Frame(new MaskElement(DateMask.Key, null, "in another window (\"Benchmark\") than the frame shows")));

        Assert.Equal(VisualStatus.Changed, result.Status);
        Assert.Contains("in another window", Assert.Single(result.MaskWarnings));
    }

    [Fact]
    public void FramesWithoutRecordedBoundsWarn()
    {
        var before = Window(100, 60, 1);
        var after = Window(100, 60, 2);

        //A baseline taken before the mask existed: masked where the element is now.
        var old = VisualDrift.Compare(before, after, Options(DateMask), "list", Frame(), Frame(new MaskElement(DateMask.Key, DateBox(100, 60))));
        Assert.Equal(VisualStatus.Unchanged, old.Status);
        Assert.Contains("baseline frame has no bounds", Assert.Single(old.MaskWarnings));

        //A run that played without knowing the mask: masked where the baseline had it.
        var unknown = VisualDrift.Compare(before, after, Options(DateMask), "list", Frame(new MaskElement(DateMask.Key, DateBox(100, 60))), Frame());
        Assert.Equal(VisualStatus.Unchanged, unknown.Status);
        Assert.Contains("did not record", Assert.Single(unknown.MaskWarnings));
    }

    [Fact]
    public void OverlappingMasksAllApply()
    {
        //Two dates side by side change; a pixel mask, an element mask and a second element mask overlap them.
        var before = Window(100, 60, 1, f => f.Fill(150, 64, 30, 8, 30, 30, 30));
        var after = Window(100, 60, 2, f => f.Fill(150, 66, 30, 8, 30, 30, 30));
        var other = VisualMask.Of(new Locator(Name: "Modified", ControlType: "Text"), name: "modified");
        var options = Options(new VisualMask(120, 55, 40, 25), DateMask, other);
        var frame = Frame(new MaskElement(DateMask.Key, DateBox(100, 60)), new MaskElement("modified", new Box(140, 58, 45, 20)));

        var result = VisualDrift.Compare(before, after, options, "list", frame, frame);

        Assert.Equal(VisualStatus.Unchanged, result.Status);
        Assert.Equal(3, result.Masked.Count);
        Assert.Empty(result.MaskWarnings);
    }

    [Fact]
    public void PaddingGrowsAndNegativePaddingKeepsTheBorderCompared()
    {
        //Bounds 6 px too small (the first digit is outside): without padding its change shows.
        var tight = new MaskElement(Dates.ToString(), new Box(106, 64, 36, 6));
        var before = Window(100, 60, 1);
        var after = Window(100, 60, 2);

        Assert.Equal(VisualStatus.Changed, VisualDrift.Compare(before, after, Options(VisualMask.Of(Dates)), "list", Frame(tight), Frame(tight)).Status);
        Assert.Equal(VisualStatus.Unchanged, VisualDrift.Compare(before, after, Options(VisualMask.Of(Dates, padding: 6)), "list", Frame(tight), Frame(tight)).Status);

        //A field: border stays compared, its text is masked with a negative padding.
        static Picture Field(int text, bool redBorder)
        {
            var frame = Picture.Filled(Width, Height, 243, 243, 243);
            var border = redBorder ? ((byte)220, (byte)40, (byte)40) : ((byte)120, (byte)120, (byte)120);
            frame.Fill(40, 40, 120, 30, border.Item1, border.Item2, border.Item3);
            frame.Fill(42, 42, 116, 26, 255, 255, 255);
            frame.Fill(50 + text * 6, 48, 40, 12, 30, 30, 30);
            return frame;
        }

        var field = new MaskElement(Dates.ToString(), new Box(40, 40, 120, 30));
        var inside = VisualMask.Of(Dates, padding: -3);

        Assert.Equal(VisualStatus.Unchanged, VisualDrift.Compare(Field(0, false), Field(3, false), Options(inside), "list", Frame(field), Frame(field)).Status);
        Assert.Equal(VisualStatus.Changed, VisualDrift.Compare(Field(0, false), Field(3, true), Options(inside), "list", Frame(field), Frame(field)).Status);
    }

    [Fact]
    public void StepOnlyElementMaskSkipsOtherSteps()
    {
        var mask = VisualMask.Of(Dates, step: "other");
        var frame = Frame(new MaskElement(mask.Key, DateBox(100, 60)));

        var result = VisualDrift.Compare(Window(100, 60, 1), Window(100, 60, 2), Options(mask), "list", frame, frame);

        Assert.Equal(VisualStatus.Changed, result.Status);
        Assert.Empty(result.Masked);
        Assert.Empty(ElementMasks.For([mask], "list"));
        Assert.Single(ElementMasks.For([mask, mask with { Padding = 3 }], "other"));
    }

    [Fact]
    public void CheckReportsMaskedAreasAndHatchesTheDiff()
    {
        var baseline = Path.Combine(_root, "baseline");
        var run = Path.Combine(_root, "run");
        var other = VisualMask.Of(new Locator(Name: "Clock", ControlType: "Text"), name: "clock");

        new StepFrames(baseline).Add("list", Window(100, 60, 1), 10, [new MaskElement(DateMask.Key, DateBox(100, 60)), new MaskElement("clock", null, "not found")]);

        //This run also has a new icon color, so the step is changed and gets a diff picture.
        new StepFrames(run).Add("list", Window(100, 100, 2, f => f.Fill(12, 30, 16, 16, 200, 60, 40)), 10,
            [new MaskElement(DateMask.Key, DateBox(100, 100)), new MaskElement("clock", null, "not found")]);

        var report = VisualDrift.Check(baseline, run, Options(DateMask, other));
        var step = Assert.Single(report.Steps);

        Assert.Equal(VisualStatus.Changed, step.Status);
        Assert.Equal(2, step.Masked!.Count);
        Assert.Contains("clock", Assert.Single(step.Warnings!));
        Assert.Contains("list: ", Assert.Single(report.MaskWarnings));
        Assert.NotNull(VisualCheck.MaskWarning(report));

        using (var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(run, VisualDriftReport.JsonFile))))
        {
            var saved = json.RootElement.GetProperty("steps")[0];
            var area = saved.GetProperty("masked")[0];
            Assert.Equal(DateMask.Key, area.GetProperty("mask").GetString());
            Assert.Equal(98, area.GetProperty("before").GetProperty("x").GetInt32());
            Assert.Equal(98, area.GetProperty("after").GetProperty("y").GetInt32());
            Assert.Equal(1, saved.GetProperty("warnings").GetArrayLength());

            var mask = json.RootElement.GetProperty("masks")[0];
            Assert.Equal("dates", mask.GetProperty("element").GetProperty("automationId").GetString());
            Assert.Equal(2, mask.GetProperty("padding").GetInt32());
            Assert.False(mask.TryGetProperty("width", out _));
        }

        //Masked pixels are hatched on both sides: stripe color where (x + y) % 8 < 2, inside the mask.
        var diff = Picture.Load(Path.Combine(run, step.Diff!));
        var offset = Width + 8;
        Assert.Equal(((byte)40, (byte)90, (byte)200), diff[100, 100]);
        Assert.Equal(((byte)40, (byte)90, (byte)200), diff[offset + 100, 100]);
        Assert.NotEqual(((byte)40, (byte)90, (byte)200), diff[offset + 104, 100]);
    }

    [Fact]
    public void StepFramesKeepElementBoundsAndReadOldIndexes()
    {
        var frames = new StepFrames(_root);
        frames.Add("list", Window(100, 60, 1), 5, [new MaskElement("k", new Box(1, 2, 3, 4)), new MaskElement("gone", null, "not found")]);
        frames.Add("plain", Window(100, 60, 1), 6);

        var loaded = StepFrames.Load(_root);
        var elements = loaded["list"]!.Elements!;
        Assert.Equal(new Box(1, 2, 3, 4), elements[0].Bounds);
        Assert.Null(elements[1].Bounds);
        Assert.Equal("not found", elements[1].Note);
        Assert.Null(loaded["plain"]!.Elements);

        //steps.json written before element masks existed.
        File.WriteAllText(Path.Combine(_root, "steps", "steps.json"), """[ { "stepId": "a", "file": "a.png", "width": 10, "height": 10, "timeMs": 1 } ]""");
        Assert.Null(StepFrames.Load(_root)["a"]!.Elements);
    }

    [Fact]
    public void ShotListsAndRegistriesTakeElementMasks()
    {
        var list = ShotList.FromJson("""
            {
              "name": "files",
              "app": { "path": "C:\\Apps\\7zFM.exe" },
              "steps": [ { "id": "open", "action": "launch" }, { "id": "list", "action": "pause", "ms": 10 } ],
              "masks": [
                { "element": { "controlType": "List", "automationId": "1001" }, "padding": -2, "step": "list", "name": "file list" },
                { "x": 0, "y": 0, "width": 50, "height": 20 }
              ]
            }
            """);

        Assert.Equal("file list", list.Masks![0].Key);
        Assert.Equal(-2, list.Masks[0].Padding);
        Assert.Single(ElementMasks.For(list.Masks, "list"));
        Assert.Empty(ElementMasks.For(list.Masks, "open"));
        Assert.Contains("\"masks\"", list.ToJson());

        Assert.Contains("no step 'nope'", Assert.Throws<InvalidDataException>(() => ShotList.FromJson("""
            { "name": "x", "app": { "path": "a.exe" }, "steps": [ { "id": "open", "action": "launch" } ],
              "masks": [ { "element": { "name": "Date" }, "step": "nope" } ] }
            """)).Message);

        var registry = VideoRegistry.Parse("""
            { "videos": [ { "id": "a", "shotList": "a", "masks": [
                { "element": { "name": "Modified", "controlType": "HeaderItem" }, "padding": 4 },
                { "x": 1, "y": 2, "width": 3, "height": 4, "step": "list" } ] } ] }
            """, Path.Combine(_root, VideoRegistry.FileName));

        var video = registry.Videos[0];
        var merged = VisualCheck.WithMasks(list, video);
        Assert.Equal(4, merged.Masks!.Count);
        Assert.Equal(4, VisualCheck.Options(video, merged).Masks.Count);
        Assert.Equal(4, merged.Masks[2].Padding);
        Assert.Same(list, VisualCheck.WithMasks(list, new RegisteredVideo("b", "b")));

        var errors = Assert.Throws<RegistryException>(() => VideoRegistry.Parse("""
            { "videos": [ { "id": "a", "shotList": "a", "masks": [
                { "element": { "name": "Date" }, "x": 1, "y": 1, "width": 5, "height": 5 },
                { "element": { "className": "Static" } } ] } ] }
            """, Path.Combine(_root, VideoRegistry.FileName))).Errors;

        Assert.Contains(errors, e => e.Contains("masks[0]") && e.Contains("either element or x/y/width/height"));
        Assert.Contains(errors, e => e.Contains("masks[1]") && e.Contains("automationId, name or controlType"));
    }
}
