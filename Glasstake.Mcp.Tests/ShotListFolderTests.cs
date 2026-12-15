using System.IO;
using System.Text.Json.Nodes;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Glasstake.Capture;
using Glasstake.Core;
using Glasstake.Direct;
using Glasstake.Editing;
using Glasstake.Editing.Cursor;
using Glasstake.Editing.Shots;
using Glasstake.Editing.Style;
using Glasstake.Editing.Zoom;
using Glasstake.Export;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Protocol;
using Xunit;
using DirectBox = Glasstake.Direct.Box;

namespace Glasstake.Mcp.Tests;

/// <summary>
/// FIX1: a take remembers the shot list folder it was filmed from, so a shot list outside the shot list store (a
/// customer's docs repository, as the CLI and the GitHub Action use it) keeps its look, cursor, brand overlays and
/// zooms; and the style/cursor/zoom tools answer with stored values and plain strings only (no computed WPF values).
/// Synthetic takes, no desktop.
/// </summary>
public sealed class ShotListFolderTests : IDisposable
{
    private const int Width = 160;
    private const int Height = 100;

    private readonly string _folder = Path.Combine(Path.GetDirectoryName(TestFolders.Recordings)!, "Fix1-" + Guid.NewGuid().ToString("N")[..8]);

    //An empty store: the shot lists of these tests are never in it.
    private readonly ShotListStore _store;

    public ShotListFolderTests()
    {
        Directory.CreateDirectory(_folder);
        _store = new ShotListStore(Path.Combine(_folder, "ShotLists"));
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
        catch (UnauthorizedAccessException)
        {
        }
    }

    #region Shot list folder outside the store

    [Fact]
    public void A_take_filmed_from_a_folder_outside_the_store_gets_its_look_cursor_brand_and_zooms()
    {
        var name = NewName();
        var docs = DocsFolder(name);
        AddStyling(docs);

        var take = NewTake(Take(name, docs));

        //Not in the store: the old lookup by name pointed at an empty folder.
        Assert.False(_store.Exists(name));
        Assert.False(new ShotListStore().Exists(name));

        //Look and brand overlays.
        Assert.Equal(new StyleLocation(docs, name), StyleLocation.Of(take));
        Assert.Equal(10, StyleLocation.Of(take).Load()?.Padding);
        Assert.Equal("#00FF00", StyleLocation.OverlaysOf(take)?.Color);
        Assert.Equal("Arial", StyleLocation.OverlaysOf(take)?.Font);

        //Cursor: the shot list's settings, the take's own folder for an override.
        var cursor = CursorLocation.Of(take);
        Assert.Equal(docs, cursor.Folder);
        Assert.Equal(take.Folder, cursor.OwnFolder);
        Assert.Equal(new CursorSettings(Scale: 2), cursor.Effective());

        //Zooms anchored in the folder's edits.json, also when a store is passed (MCP).
        Assert.Equal(docs, ZoomPlan.Locate(take, _store).ShotListFolder);
        var zoom = Assert.Single(ZoomPlan.List(take, store: _store));
        Assert.True(zoom.Anchored);
        Assert.NotNull(zoom.StartMs);
        Assert.NotNull(ZoomPlan.For(take));

        //A version of the take (what reshoot exports) finds the same folder through its Edit.json.
        var version = NewRecording(take.Id + " edit 1");
        ReviewFiles.WriteEdit(version.Folder, new EditRecord(take.Id, take.Id, "reshoot", ["Re-shot"], Enumerable.Range(0, 12).Select(s => new SourceSpan(s * 100, s * 100 + 100)).ToList(), [], DateTime.Now));

        Assert.Equal(new StyleLocation(docs, name), StyleLocation.Of(version));
        Assert.Equal(new CursorSettings(Scale: 2), CursorLocation.Of(version).Effective());
        Assert.Equal(docs, ZoomPlan.Locate(version).ShotListFolder);

        //Export (film/reshoot --export, check --reshoot): the look's padding grows the frame.
        var request = RecordingExport.RequestFor(version, ExportFormat.Gif, Path.Combine(_folder, "out.gif"));
        Assert.Equal((Width + 20, Height + 20), request.OutputSize);
        Assert.NotNull(request.Painter);
    }

    [Fact]
    public void A_take_without_a_folder_or_with_a_deleted_one_uses_the_store_by_name()
    {
        var name = NewName();

        //Takes filmed before FIX1 have no folder.
        Assert.Equal(_store.FolderOf(name), Take(name, null).FolderIn(_store));

        var gone = Path.Combine(_folder, "gone", name);
        Assert.Equal(_store.FolderOf(name), Take(name, gone).FolderIn(_store));

        //A folder that is there wins over the store.
        var docs = DocsFolder(name);
        Assert.Equal(docs, Take(name, docs).FolderIn(_store));
    }

    [Fact]
    public void Shots_json_keeps_the_folder_and_old_files_load_without_it()
    {
        var name = NewName();
        var docs = DocsFolder(name);
        var folder = Path.Combine(_folder, "shots");
        Directory.CreateDirectory(folder);

        Take(name, docs).Save(folder);
        Assert.Contains("\"shotListFolder\"", File.ReadAllText(Path.Combine(folder, ShotTake.FileName)));
        Assert.Equal(docs, ShotTake.Load(folder)?.ShotListFolder);

        //Without a folder nothing new is written, and such a file (from before FIX1) loads with none.
        Take(name, null).Save(folder);
        Assert.DoesNotContain("shotListFolder", File.ReadAllText(Path.Combine(folder, ShotTake.FileName)));
        Assert.Null(ShotTake.Load(folder)?.ShotListFolder);
    }

    [Fact]
    public void Edits_made_on_a_take_are_remembered_in_its_folder()
    {
        var name = NewName();
        var docs = DocsFolder(name);
        var caption = new AnchoredEdit("hi", AnchorKind.Caption, new StepAnchor("export"), "Click Export");

        ShotEdits.Remember(Take(name, docs), [caption], _store);

        Assert.Equal(new[] { caption }, ShotEdits.Load(docs).Edits.ToArray());
        Assert.False(Directory.Exists(_store.FolderOf(name)));
    }

    #endregion

    #region Tool answers

    [Fact]
    public void Get_style_get_cursor_and_list_zooms_show_stored_values_and_plain_strings_only()
    {
        var name = NewName();
        var docs = DocsFolder(name);
        AddStyling(docs);
        var take = NewTake(Take(name, docs));
        var session = new RecordingSession(new NoCapture(), NullLogger<RecordingSession>.Instance);

        var style = Text(new StyleTools(session).GetStyle(take.Id));
        NoComputedValues(style);
        Assert.Contains(Path.Combine(docs, VideoStyle.FileName), style);
        Assert.Contains("\"font\": \"Arial\"", style);
        Assert.Contains("Overlay style in effect: font Arial", style);
        Assert.Contains("textColor #FFFFFF", style);
        Assert.Contains("color #00FF00", style);

        var cursor = Text(new CursorTools(session).GetCursor(take.Id));
        NoComputedValues(cursor);
        Assert.Contains(Path.Combine(docs, CursorSettings.FileName), cursor);

        var zooms = Text(new ZoomTools(session, NullLogger<ZoomTools>.Instance).ListZooms(take.Id));
        NoComputedValues(zooms);
        var info = JsonNode.Parse(zooms)!;
        Assert.Equal(Path.Combine(docs, ShotEdits.FileName), info["editsFile"]?.GetValue<string>());
        Assert.Single(info["zooms"]!.AsArray());
    }

    [Fact]
    public void The_effective_overlay_style_is_plain_text_with_defaults_filled_in()
    {
        Assert.Equal("font Segoe UI, fontSize auto, textColor #FFFFFF, boxColor #B4000000, backdrop box, color #E5484D, thickness auto, dim 0.5, fade 0/0 ms",
            OverlayStyle.Empty.DescribeEffective());

        Assert.Equal("font Arial, fontSize 28, textColor #000000, boxColor #E6FFFFFF, backdrop shadow, color #3B82F6, thickness 5, dim 0.8, fade 300/500 ms",
            new OverlayStyle("Arial", 28, "#000000", "#E6FFFFFF", CaptionBackdrop.Shadow, 0.25, 0.75, "#3B82F6", 5, 0.8, 300, 500).DescribeEffective());
    }

    #endregion

    #region Files keep their fields

    private static readonly string[] OverlayKeys = ["font", "fontSize", "textColor", "boxColor", "backdrop", "x", "y", "color", "thickness", "dim", "fadeInMs", "fadeOutMs"];

    [Fact]
    public void A_brand_file_holds_only_the_stored_overlay_values_and_round_trips()
    {
        var full = new OverlayStyle("Arial", 28, "#000000", "#E6FFFFFF", CaptionBackdrop.Shadow, 0.25, 0.75, "#3B82F6", 5, 0.8, 300, 500);
        var brand = new Brand("Acme", new VideoStyle("#111111", null, Padding: 20), full);

        var path = Brands.Save(brand, "acme.json", _folder);
        var json = File.ReadAllText(path);
        var node = JsonNode.Parse(json)!.AsObject();

        NoComputedValues(json);
        Assert.Equal(new[] { "name", "look", "overlays" }, node.Select(s => s.Key).ToArray());
        Assert.Equal(OverlayKeys, node["overlays"]!.AsObject().Select(s => s.Key).ToArray());
        Assert.Equal(brand.Validate(), Brands.Load("acme.json", _folder));

        //Overlay values left out stay null (written: null means Glasstake's default).
        Brands.Save(brand with { Overlays = new OverlayStyle(Color: "#00FF00") }, "acme.json", _folder);
        var partial = JsonNode.Parse(File.ReadAllText(path))!["overlays"]!.AsObject();
        Assert.Equal(OverlayKeys, partial.Select(s => s.Key).ToArray());
        Assert.Equal("#00FF00", partial["color"]!.GetValue<string>());
        Assert.Null(partial["font"]);
    }

    [Fact]
    public void Edits_style_cursor_json_hold_only_stored_values_and_round_trip()
    {
        var edits = new ShotEdits(
        [
            new AnchoredEdit("c", AnchorKind.Caption, new StepAnchor("export"), "Hi", Style: new OverlayStyle(Font: "Arial", TextColor: "#000000")),
            new AnchoredEdit("a", AnchorKind.Arrow, new StepAnchor("export"), FollowElement: true, Style: new OverlayStyle(X: 0.1, Y: 0.9, Color: "#3B82F6"))
        ]);

        edits.Save(_folder);
        var editsJson = File.ReadAllText(Path.Combine(_folder, ShotEdits.FileName));
        var saved = JsonNode.Parse(editsJson)!["edits"]!.AsArray();

        NoComputedValues(editsJson);
        Assert.Equal(new[] { "font", "textColor" }, saved[0]!["style"]!.AsObject().Select(s => s.Key).ToArray());
        Assert.Equal(new[] { "x", "y", "color" }, saved[1]!["style"]!.AsObject().Select(s => s.Key).ToArray());
        Assert.Equal(edits.Edits, ShotEdits.Load(_folder).Edits);

        var look = new VideoStyle("#FFFFFF", null, Padding: 10, CornerRadius: 0, Shadow: 0);
        look.Save(_folder);
        var styleJson = File.ReadAllText(Path.Combine(_folder, VideoStyle.FileName));
        NoComputedValues(styleJson);
        Assert.Equal(new[] { "background", "backgroundTo", "gradientAngle", "padding", "cornerRadius", "shadow", "shadowBlur", "shadowOffset", "aspect" }, JsonNode.Parse(styleJson)!.AsObject().Select(s => s.Key).ToArray());
        Assert.Equal(look, VideoStyle.Load(_folder));

        var cursor = new CursorSettings(Scale: 2, ClickEffect: "ring");
        cursor.Save(_folder);
        var cursorJson = File.ReadAllText(Path.Combine(_folder, CursorSettings.FileName));
        NoComputedValues(cursorJson);
        Assert.Equal(new[] { "enabled", "scale", "smoothing", "clickEffect", "clickColor" }, JsonNode.Parse(cursorJson)!.AsObject().Select(s => s.Key).ToArray());
        Assert.Equal(cursor, CursorSettings.Load(_folder));
    }

    [Fact]
    public void Files_written_before_FIX1_with_computed_values_still_load()
    {
        //Brand files and edits.json saved before FIX1 carried the computed values (a WPF color as an object).
        var json = """
        {
          "name": "Old",
          "look": null,
          "overlays": {
            "font": "Arial", "fontSize": null, "textColor": null, "boxColor": null, "backdrop": null, "x": null, "y": null,
            "color": "#00FF00", "thickness": null, "dim": null, "fadeInMs": null, "fadeOutMs": null,
            "fontOrDefault": "Arial",
            "textColorOrDefault": { "a": 255, "r": 255, "g": 255, "b": 255, "scA": 1, "scR": 1, "scG": 1, "scB": 1, "colorContext": null },
            "backdropOrDefault": "box"
          }
        }
        """;

        File.WriteAllText(Path.Combine(_folder, "old.json"), json);
        Assert.Equal(new Brand("Old", null, new OverlayStyle(Font: "Arial", Color: "#00FF00")), Brands.Load("old.json", _folder));
    }

    #endregion

    private static void NoComputedValues(string text)
    {
        Assert.DoesNotContain("OrDefault", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("colorContext", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\"scA\"", text, StringComparison.OrdinalIgnoreCase);
    }

    private static string Text(IEnumerable<ContentBlock> blocks) => string.Join("\n", blocks.OfType<TextContentBlock>().Select(s => s.Text));

    private static string NewName() => "fix1-" + Guid.NewGuid().ToString("N")[..8];

    /// <summary>
    /// A shot list folder in a "docs repository" under the test folder, far from any shot list store.
    /// </summary>
    private string DocsFolder(string name)
    {
        var folder = Path.Combine(_folder, "docs-repo", "docs", "videos", name);
        Directory.CreateDirectory(folder);
        List(name).Save(folder);
        return Path.GetFullPath(folder);
    }

    /// <summary>
    /// The styling files of the styled demo, in small: a look on a brand next to the folder (relative path), a cursor
    /// and a zoom on the Export button anchored to steps.
    /// </summary>
    private static void AddStyling(string docs)
    {
        Brands.Save(new Brand("Docs", null, new OverlayStyle(Font: "Arial", Color: "#00FF00")), "../brand.json", docs);
        new VideoStyle("#FFFFFF", null, Padding: 10, CornerRadius: 0, Shadow: 0, Brand: "../brand.json").Save(docs);
        new CursorSettings(Scale: 2).Save(docs);
        new ShotEdits(
        [
            new AnchoredEdit("zoom-export", AnchorKind.Zoom, new StepAnchor("customer", EndStepId: "export"), FollowElement: true, ElementStepId: "export", Padding: 4, ZoomLevel: 2, EaseMs: 200)
        ]).Save(docs);
    }

    private static ShotList List(string name) => new()
    {
        Name = name,
        App = new AppTarget(@"C:\Apps\Invoices.exe"),
        Steps =
        [
            new ShotStep("open", ShotAction.Launch),
            new ShotStep("customer", ShotAction.Type, new Locator("CustomerBox", "Customer", "Edit"), "Acme Corp"),
            new ShotStep("export", ShotAction.Click, new Locator("ExportButton", "Export", "Button"))
        ]
    };

    private static ShotTake Take(string name, string? folder) => new(name, new DateTime(2026, 12, 15), new DirectBox(0, 0, Width, Height),
    [
        new TakeStep("open", ShotAction.Launch, StepStatus.Done, 0, 400),
        new TakeStep("customer", ShotAction.Type, StepStatus.Done, 400, 800, new DirectBox(20, 20, 60, 16)),
        new TakeStep("export", ShotAction.Click, StepStatus.Done, 800, 1200, new DirectBox(100, 60, 40, 16), Click: new TakeClick(120, 68, 1000))
    ], ShotListFolder: folder);

    private static Recording NewTake(ShotTake shots)
    {
        var take = NewRecording("Fix1 " + Guid.NewGuid().ToString("N")[..8]);
        shots.Save(take.Folder);
        return Recording.Load(take.Folder)!;
    }

    /// <summary>
    /// 12 frames of 100 ms in the test recording store.
    /// </summary>
    private static Recording NewRecording(string id)
    {
        var recording = new Recording(RecordingStore.FolderOf(id)) { Width = Width, Height = Height };
        Directory.CreateDirectory(recording.Folder);

        for (var n = 0; n < 12; n++)
        {
            var pixels = Enumerable.Repeat(0xFF000000u | (uint)(n * 20) << 16 | 0x7878, Width * Height).ToArray();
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
