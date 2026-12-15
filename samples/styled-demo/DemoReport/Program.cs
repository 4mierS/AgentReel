using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Glasstake.Core;
using Glasstake.Editing;
using Glasstake.Editing.Cursor;
using Glasstake.Editing.Shots;
using Glasstake.Editing.Style;
using Glasstake.Editing.Zoom;
using Glasstake.Export;

namespace Glasstake.StyledDemo;

/// <summary>
/// styled-demo-report stills|summary|mcp: the report of the styled demo workflow.
/// <list type="bullet">
/// <item>stills --label v1 --version &lt;version folder&gt; --shot-list &lt;folder&gt; --out &lt;dir&gt; [--preset youtube]
/// [--previous &lt;version folder&gt;] [--mp4 &lt;file&gt;] [--reshoot-text &lt;file&gt;]: PNG stills of the version exactly as the
/// export paints them (same request as the CLI's export), and &lt;out&gt;/&lt;label&gt;/facts.json.</item>
/// <item>summary --out &lt;dir&gt;: summary.md and contact-sheet.png from v1/facts.json and v2/facts.json.</item>
/// <item>mcp --server &lt;Glasstake.Mcp.exe&gt; --version &lt;version folder&gt; --out &lt;dir&gt;: get_style, get_cursor and
/// list_zooms over stdio (read only), as Claude would call them.</item>
/// </list>
/// </summary>
public static class Program
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length == 0)
        {
            Console.Error.WriteLine("styled-demo-report stills|summary|mcp [options]");
            return 1;
        }

        try
        {
            var options = Options.Parse(args[1..]);

            return args[0] switch
            {
                "stills" => Stills(options),
                "summary" => Summary(options),
                "mcp" => McpAsync(options).GetAwaiter().GetResult(),
                _ => throw new ArgumentException($"Unknown command '{args[0]}'.")
            };
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("styled-demo-report: " + ex);
            return 1;
        }
    }

    #region Stills and facts

    private static int Stills(Options options)
    {
        var label = options.Required("label");
        var version = Recording.Load(Path.GetFullPath(options.Required("version"))) ?? throw new InvalidOperationException("The version cannot be read: " + options.Required("version"));
        var shotListFolder = Path.GetFullPath(options.Required("shot-list"));
        var output = Path.Combine(Path.GetFullPath(options.Required("out")), label);
        var stillsFolder = Path.Combine(output, "stills");
        Directory.CreateDirectory(stillsFolder);

        var (original, take) = Takes.Of(version) ?? throw new InvalidOperationException($"'{version.Id}' is no take of a shot list.");
        var previous = options.Get("previous") is { } previousFolder && Recording.Load(Path.GetFullPath(previousFolder)) is { } before ? Takes.Of(before)?.Take : null;

        //Exactly what the CLI exports: the preset's settings, the look of style.json, zooms and cursor from the shot list.
        var preset = options.Get("preset") ?? "youtube";
        var settings = ExportChoices.Resolve(preset, ExportFormat.Mp4);
        var style = StyleLocation.Of(version).Load();
        var request = RecordingExport.RequestFor(version, settings, style, Path.Combine(output, "not-written.mp4"));
        var painter = new FramePainter(request);

        Console.WriteLine($"{label}: version '{version.Id}' ({version.Frames.Count} frames, {version.Duration} ms, {version.Width}x{version.Height}); export {request.Frames.Count} frames, {request.OutputSize.Width}x{request.OutputSize.Height}.");

        //Where each step plays in the version (the version is the take with the anchored edits; cuts would move times).
        //Without a usable edit chain, a version as long as its take keeps the take's times.
        var sameTime = version.Duration == original.Duration;
        (int StartMs, int EndMs)? Map(int start, int end) => Takes.InRecording(version, original, start, end) ?? (sameTime ? (start, end) : null);

        var steps = take.Steps.Select(s => new
        {
            Step = s,
            Range = s.Played ? Map(s.StartMs, Math.Max(s.StartMs + 1, s.EndMs)) : null,
            Click = s.Click is { } click ? Map(click.Ms, click.Ms + 1)?.StartMs : null
        }).ToList();

        var stills = new List<JsonObject>();

        void Still(string key, int timeMs, string? stepId, string what)
        {
            var time = Math.Clamp(timeMs, 0, Math.Max(0, version.Duration - 1));
            var file = $"{label}-{key}.png";
            painter.Save(time, Path.Combine(stillsFolder, file));
            stills.Add(new JsonObject { ["key"] = key, ["file"] = $"{label}/stills/{file}", ["timeMs"] = time, ["stepId"] = stepId, ["what"] = what });
        }

        Still("00-start", 200, null, "first frame: the look (brand background, padding, corners, shadow) before any step");

        var index = 1;

        foreach (var item in steps.Where(w => w.Range != null))
        {
            var (start, end) = item.Range!.Value;
            var key = $"{index++:00}-{item.Step.StepId}";
            Still(key, start + (int)((end - start) * 0.6), item.Step.StepId, $"step \"{item.Step.StepId}\" at 60 % (captions, highlights, badges; zoom held on a zoomed step)");

            if (item.Click is { } click)
                Still(key + "-click", click + 150, item.Step.StepId, $"step \"{item.Step.StepId}\" 150 ms after the click (cursor and ripple)");
        }

        //The zooms as the export plays them, and a frame in the middle of each one's hold.
        var zooms = ZoomPlan.List(version);

        foreach (var zoom in zooms.Where(w => w.StartMs != null && w.EndMs != null))
            Still($"zoom-{zoom.Id}", (zoom.StartMs!.Value + zoom.EndMs!.Value) / 2, null, $"zoom \"{zoom.Id}\" held (middle of its range)");

        //Where the anchored edits landed on this take (the same placement the re-shoot made).
        var edits = ShotEdits.Load(shotListFolder);
        var resolution = Anchors.Resolve(edits.Edits, take, original.Duration, original.Width, original.Height, previous);
        var placed = resolution.Placed.Select(s => new JsonObject
        {
            ["id"] = s.Edit.Id,
            ["kind"] = s.Edit.Kind.ToString().ToLowerInvariant(),
            ["describe"] = s.Edit.Describe(),
            ["placed"] = true,
            ["startMs"] = s.StartMs,
            ["endMs"] = s.EndMs,
            ["area"] = s.Area is { } a ? Area(a) : null,
            ["note"] = s.Note
        });
        var dropped = resolution.Dropped.Select(s => new JsonObject
        {
            ["id"] = s.Edit.Id,
            ["kind"] = s.Edit.Kind.ToString().ToLowerInvariant(),
            ["describe"] = s.Edit.Describe(),
            ["placed"] = false,
            ["reason"] = s.Reason
        });

        var cursor = CursorLocation.Of(version).Effective();
        var styleFolder = StyleLocation.Of(version).Folder;
        var mp4 = options.Get("mp4") is { } mp4Path && File.Exists(mp4Path) ? new FileInfo(mp4Path) : null;

        var facts = new JsonObject
        {
            ["label"] = label,
            ["versionId"] = version.Id,
            ["versionFolder"] = version.Folder,
            ["takeId"] = original.Id,
            ["recordingSize"] = $"{version.Width}x{version.Height}",
            ["rawFrames"] = original.Frames.Count,
            ["rawDurationMs"] = original.Duration,
            ["versionFrames"] = version.Frames.Count,
            ["versionDurationMs"] = version.Duration,
            ["exportFrames"] = request.Frames.Count,
            ["exportDurationMs"] = request.Frames.Sum(s => s.DelayMs),
            ["exportSize"] = $"{request.OutputSize.Width}x{request.OutputSize.Height}",
            ["preset"] = preset,
            ["mp4"] = mp4 == null ? null : new JsonObject { ["file"] = mp4.Name, ["bytes"] = mp4.Length },
            ["styleFolder"] = styleFolder,
            ["brand"] = VideoStyle.BrandOf(styleFolder),
            ["look"] = style == null ? null : JsonSerializer.SerializeToNode(style, Json),
            ["brandOverlays"] = StyleLocation.OverlaysOf(version) is { } overlays ? JsonSerializer.SerializeToNode(overlays, Json) : null,
            ["cursor"] = cursor == null ? null : JsonSerializer.SerializeToNode(cursor, Json),
            ["steps"] = new JsonArray(steps.Select(s => (JsonNode)new JsonObject
            {
                ["id"] = s.Step.StepId,
                ["action"] = s.Step.Action.ToString().ToLowerInvariant(),
                ["status"] = s.Step.Status.ToString().ToLowerInvariant(),
                ["drift"] = s.Step.Drift?.ToString().ToLowerInvariant(),
                ["startMs"] = s.Range?.StartMs,
                ["endMs"] = s.Range?.EndMs,
                ["element"] = s.Step.Element is { } e ? $"{e.X},{e.Y} {e.Width}x{e.Height}" : null,
                ["elementX"] = s.Step.Element?.X,
                ["elementY"] = s.Step.Element?.Y,
                ["clickMs"] = s.Click
            }).ToArray()),
            ["edits"] = new JsonArray([.. placed, .. dropped]),
            ["zooms"] = JsonSerializer.SerializeToNode(zooms, Json),
            ["stills"] = new JsonArray(stills.Select(s => (JsonNode)s).ToArray()),
            ["reshootSummary"] = options.Get("reshoot-text") is { } text && File.Exists(text) ? File.ReadAllText(text) : null
        };

        File.WriteAllText(Path.Combine(output, "facts.json"), facts.ToJsonString(Json));
        Console.WriteLine($"{label}: {stills.Count} stills, {resolution.Placed.Count} edits placed, {resolution.Dropped.Count} dropped → {output}");
        return 0;
    }

    private static string Area(Rect a) => string.Create(CultureInfo.InvariantCulture, $"{(int)a.X},{(int)a.Y} {(int)a.Width}x{(int)a.Height}");

    /// <summary>
    /// Paints single frames of an export request the way <see cref="Exporter"/> does (seek, then paint the chain).
    /// </summary>
    private sealed class FramePainter(ExportRequest request)
    {
        private readonly int[] _starts = Starts(request.Frames);

        private static int[] Starts(IReadOnlyList<ExportFrame> frames)
        {
            var starts = new int[frames.Count];
            var time = 0;

            for (var i = 0; i < frames.Count; i++)
            {
                starts[i] = time;
                time += frames[i].DelayMs;
            }

            return starts;
        }

        public void Save(int timeMs, string path)
        {
            var index = Array.BinarySearch(_starts, timeMs);

            if (index < 0)
                index = Math.Max(0, ~index - 1);

            var source = new uint[request.Width * request.Height];
            Read(request.Frames[index].Path, source, request.Width, request.Height);

            var (width, height) = request.OutputSize;
            var target = request.Painter == null ? source : new uint[width * height];
            (request.Painter as ITimedPainter)?.Seek(_starts[index]);
            request.Painter?.Paint(source, request.Width, request.Height, target);

            SavePng(target, width, height, path);
        }
    }

    /// <summary>
    /// A frame as BGRA pixels of a fixed size (cropped or padded with black), as the exporter reads it.
    /// </summary>
    private static void Read(string path, uint[] pixels, int width, int height)
    {
        using var stream = File.OpenRead(path);
        BitmapSource source = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad).Frames[0];

        if (source.Format != PixelFormats.Bgra32)
            source = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);

        var w = Math.Min(width, source.PixelWidth);
        var h = Math.Min(height, source.PixelHeight);
        Array.Fill(pixels, 0xFF000000);
        var row = new uint[w];

        for (var y = 0; y < h; y++)
        {
            source.CopyPixels(new Int32Rect(0, y, w, 1), row, w * 4, 0);
            row.CopyTo(pixels, y * width);
        }
    }

    private static void SavePng(uint[] pixels, int width, int height, string path)
    {
        var opaque = new uint[width * height];

        for (var i = 0; i < opaque.Length; i++)
            opaque[i] = pixels[i] | 0xFF000000;

        SavePng(BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, opaque, width * 4), path);
    }

    private static void SavePng(BitmapSource bitmap, string path)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    #endregion

    #region Summary and contact sheet

    private static int Summary(Options options)
    {
        var output = Path.GetFullPath(options.Required("out"));
        var v1 = Load(Path.Combine(output, "v1", "facts.json"));
        var v2 = Load(Path.Combine(output, "v2", "facts.json"));

        if (v1 == null && v2 == null)
            throw new InvalidOperationException("Neither v1/facts.json nor v2/facts.json exists: nothing to summarize.");

        var md = new StringBuilder();
        md.AppendLine("# Styled demo: WPF sample v1 → v2");
        md.AppendLine();
        md.AppendLine("One shot list (`samples/styled-demo`) with step-anchored edits (captions with a caption style, highlights, an arrow, number badges, a zoom), the own cursor (`cursor.json`), a brand (`GLASSTAKE_BRANDS`) and a look (`style.json`, exported with the `youtube` preset). v1 is filmed and styled with `glasstake reshoot`; v2 comes from `glasstake check --reshoot` against the sample's next release (`--v2`: Export moved to the right, Customer is now Client) and is approved with `glasstake approve`. Every picture below is painted by the export chain (cursor → zoom → look → preset size).");
        md.AppendLine();

        md.AppendLine("## Videos");
        md.AppendLine();
        md.AppendLine("| | Version | Take frames | Take duration | Version frames | Export frames | Export duration | Size | MP4 |");
        md.AppendLine("|---|---|---|---|---|---|---|---|---|");

        foreach (var facts in new[] { v1, v2 }.OfType<JsonObject>())
            md.AppendLine(CultureInfo.InvariantCulture, $"| {facts["label"]} | `{facts["versionId"]}` | {facts["rawFrames"]} | {Seconds(facts["rawDurationMs"])} | {facts["versionFrames"]} | {facts["exportFrames"]} | {Seconds(facts["exportDurationMs"])} | {facts["recordingSize"]} → {facts["exportSize"]} | {Mp4(facts)} |");

        md.AppendLine();
        md.AppendLine("## Edits: what carried over to v2");
        md.AppendLine();
        md.AppendLine("| Edit | Kind | v1 | v2 | Carried over |");
        md.AppendLine("|---|---|---|---|---|");

        var ids = Edits(v1).Select(s => s.Id).Concat(Edits(v2).Select(s => s.Id)).Distinct().ToList();
        var carried = 0;

        foreach (var id in ids)
        {
            var one = Edits(v1).Where(w => w.Id == id).Select(s => s.Node).FirstOrDefault();
            var two = Edits(v2).Where(w => w.Id == id).Select(s => s.Node).FirstOrDefault();
            var kind = (one ?? two)?["kind"]?.ToString();
            var ok = two?["placed"]?.GetValue<bool>() == true;
            carried += ok ? 1 : 0;
            md.AppendLine($"| `{id}` | {kind} | {Edit(one)} | {Edit(two)} | {(two == null ? "–" : ok ? "yes" : "**no**")} |");
        }

        md.AppendLine();
        md.AppendLine(CultureInfo.InvariantCulture, $"**{carried} of {ids.Count} edits carried over to v2.** The look, brand and cursor are not edits of the take: they live with the shot list and apply to every export (see below).");
        md.AppendLine();

        md.AppendLine("## Steps");
        md.AppendLine();
        md.AppendLine("| Step | v1 element | v2 element | v2 drift | Moved |");
        md.AppendLine("|---|---|---|---|---|");

        foreach (var step in Steps(v1).Select(s => s.Id).Concat(Steps(v2).Select(s => s.Id)).Distinct())
        {
            var one = Steps(v1).Where(w => w.Id == step).Select(s => s.Node).FirstOrDefault();
            var two = Steps(v2).Where(w => w.Id == step).Select(s => s.Node).FirstOrDefault();
            var moved = one?["elementX"] is { } x1 && two?["elementX"] is { } x2 && one["elementY"] is { } y1 && two["elementY"] is { } y2
                ? string.Create(CultureInfo.InvariantCulture, $"{x2.GetValue<int>() - x1.GetValue<int>():+0;-0;0}, {y2.GetValue<int>() - y1.GetValue<int>():+0;-0;0} px")
                : "";
            md.AppendLine($"| `{step}` | {one?["element"]?.ToString() ?? "–"} | {two?["element"]?.ToString() ?? "–"} | {two?["drift"]?.ToString() ?? two?["status"]?.ToString() ?? "–"} | {moved} |");
        }

        md.AppendLine();
        md.AppendLine("## Zooms");
        md.AppendLine();

        foreach (var facts in new[] { v1, v2 }.OfType<JsonObject>())
        {
            foreach (var zoom in facts["zooms"]?.AsArray() ?? [])
                md.AppendLine(CultureInfo.InvariantCulture, $"- {facts["label"]}: `{zoom?["id"]}` {zoom?["description"]}; plays {zoom?["startMs"]?.ToString() ?? "–"}–{zoom?["endMs"]?.ToString() ?? "–"} ms; view {View(zoom?["view"])}; {zoom?["note"]}");
        }

        md.AppendLine();
        md.AppendLine("## Look, brand and cursor in effect");
        md.AppendLine();

        foreach (var facts in new[] { v1, v2 }.OfType<JsonObject>())
        {
            md.AppendLine(CultureInfo.InvariantCulture, $"- {facts["label"]}: brand `{facts["brand"]?.ToString() ?? "none"}`; look `{Compact(facts["look"])}`; brand overlays `{Compact(facts["brandOverlays"])}`; cursor `{Compact(facts["cursor"])}`");
        }

        md.AppendLine();
        md.AppendLine("## What the re-shoots reported");

        foreach (var facts in new[] { v1, v2 }.OfType<JsonObject>())
        {
            if (facts["reshootSummary"]?.ToString() is not { Length: > 0 } text)
                continue;

            md.AppendLine();
            md.AppendLine(CultureInfo.InvariantCulture, $"{facts["label"]}:");
            md.AppendLine();
            md.AppendLine("```");
            md.AppendLine(text.TrimEnd());
            md.AppendLine("```");
        }

        md.AppendLine();
        md.AppendLine("## Stills");
        md.AppendLine();
        md.AppendLine("`contact-sheet.png`: one row per moment, v1 left, v2 right. Single stills are in `v1/stills/` and `v2/stills/`:");
        md.AppendLine();

        foreach (var facts in new[] { v1, v2 }.OfType<JsonObject>())
        {
            foreach (var still in facts["stills"]?.AsArray() ?? [])
                md.AppendLine(CultureInfo.InvariantCulture, $"- `{still?["file"]}` at {still?["timeMs"]} ms: {still?["what"]}");
        }

        var sheet = ContactSheet(output, v1, v2);
        md.AppendLine();
        md.AppendLine(sheet == null ? "No contact sheet (no stills)." : $"Contact sheet: `{Path.GetFileName(sheet)}`.");

        File.WriteAllText(Path.Combine(output, "summary.md"), md.ToString());
        Console.WriteLine(md.ToString());
        return 0;
    }

    private static JsonObject? Load(string path) => File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path))?.AsObject() : null;

    private static List<(string Id, JsonNode Node)> Edits(JsonObject? facts) =>
        (facts?["edits"]?.AsArray() ?? []).OfType<JsonNode>().Select(s => (s["id"]!.ToString(), s)).ToList();

    private static List<(string Id, JsonNode Node)> Steps(JsonObject? facts) =>
        (facts?["steps"]?.AsArray() ?? []).OfType<JsonNode>().Select(s => (s["id"]!.ToString(), s)).ToList();

    private static string Edit(JsonNode? node)
    {
        if (node == null)
            return "–";

        if (node["placed"]?.GetValue<bool>() != true)
            return "dropped: " + Cell(node["reason"]?.ToString());

        var area = node["area"]?.ToString();
        return Cell($"{node["startMs"]}–{node["endMs"]} ms{(area == null ? "" : $", at {area}")}; {node["note"]}");
    }

    private static string Cell(string? text) => (text ?? "").Replace("|", "\\|", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal);

    private static string Seconds(JsonNode? ms) => ms == null ? "–" : (ms.GetValue<int>() / 1000.0).ToString("0.0 s", CultureInfo.InvariantCulture);

    private static string Mp4(JsonObject facts) => facts["mp4"] is { } mp4
        ? $"`{mp4["file"]}` ({(mp4["bytes"]!.GetValue<long>() / 1048576.0).ToString("0.00", CultureInfo.InvariantCulture)} MB)"
        : "–";

    private static string View(JsonNode? view) => view == null ? "–" : Compact(view);

    private static string Compact(JsonNode? node) => node == null ? "none" : node.ToJsonString().Replace("|", "\\|", StringComparison.Ordinal);

    /// <summary>
    /// One row per still key (v1 left, v2 right), each scaled to 560 px wide, with labels.
    /// </summary>
    private static string? ContactSheet(string output, JsonObject? v1, JsonObject? v2)
    {
        var keys = new[] { v1, v2 }.OfType<JsonObject>()
            .SelectMany(s => (s["stills"]?.AsArray() ?? []).OfType<JsonNode>().Select(n => n["key"]!.ToString()))
            .Distinct().Order(StringComparer.Ordinal).ToList();

        if (keys.Count == 0)
            return null;

        const double cell = 560;
        const double gap = 12;
        const double label = 22;

        BitmapSource? Image(JsonObject? facts, string key)
        {
            var still = (facts?["stills"]?.AsArray() ?? []).OfType<JsonNode>().FirstOrDefault(f => f["key"]!.ToString() == key);
            var path = still == null ? null : Path.Combine(output, still["file"]!.ToString());

            if (path == null || !File.Exists(path))
                return null;

            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.UriSource = new Uri(path);
            image.EndInit();
            image.Freeze();
            return image;
        }

        var rows = keys.Select(k => (Key: k, Left: Image(v1, k), Right: Image(v2, k))).ToList();
        var heights = rows.Select(r => Math.Max(Scaled(r.Left), Scaled(r.Right))).ToList();
        var width = (int)(gap * 3 + cell * 2);
        var height = (int)(gap + label + rows.Count * (label + gap) + heights.Sum(s => s + gap));

        static double Scaled(BitmapSource? image) => image == null ? 40 : cell * image.PixelHeight / image.PixelWidth;

        var typeface = new Typeface("Segoe UI");
        var visual = new DrawingVisual();

        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x18, 0x18, 0x1B)), null, new Rect(0, 0, width, height));
            var y = gap;

            Text(dc, "v1 (the published build)", gap, y);
            Text(dc, "v2 (the next release, re-shot)", gap * 2 + cell, y);
            y += label + gap;

            for (var i = 0; i < rows.Count; i++)
            {
                Text(dc, rows[i].Key, gap, y);
                y += label;

                if (rows[i].Left is { } left)
                    dc.DrawImage(left, new Rect(gap, y, cell, Scaled(left)));
                else
                    Text(dc, "(none)", gap, y + 8);

                if (rows[i].Right is { } right)
                    dc.DrawImage(right, new Rect(gap * 2 + cell, y, cell, Scaled(right)));
                else
                    Text(dc, "(none)", gap * 2 + cell, y + 8);

                y += heights[i] + gap;
            }
        }

        void Text(DrawingContext dc, string text, double x, double y) =>
            dc.DrawText(new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, 15, Brushes.White, 1.0), new Point(x, y));

        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);

        var path = Path.Combine(output, "contact-sheet.png");
        SavePng(bitmap, path);
        return path;
    }

    #endregion

    #region MCP over stdio (read only)

    private static async Task<int> McpAsync(Options options)
    {
        var server = Path.GetFullPath(options.Required("server"));
        var version = Recording.Load(Path.GetFullPath(options.Required("version"))) ?? throw new InvalidOperationException("The version cannot be read.");
        var output = Path.Combine(Path.GetFullPath(options.Required("out")), "mcp");
        Directory.CreateDirectory(output);

        var zoom = ZoomPlan.List(version).FirstOrDefault(f => f.StartMs != null && f.EndMs != null);
        var previewMs = zoom == null ? version.Duration / 2 : (zoom.StartMs!.Value + zoom.EndMs!.Value) / 2;

        var info = new ProcessStartInfo(server)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
            CreateNoWindow = true
        };

        using var process = Process.Start(info) ?? throw new InvalidOperationException("Glasstake.Mcp did not start.");
        var stderr = new StringBuilder();
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data != null)
                lock (stderr)
                    stderr.AppendLine(e.Data);
        };
        process.BeginErrorReadLine();

        var log = new StringBuilder();
        var nextId = 0;

        async Task<JsonNode> Request(string method, JsonObject parameters, TimeSpan timeout)
        {
            var id = ++nextId;
            var message = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = parameters };
            await process.StandardInput.WriteAsync(message.ToJsonString() + "\n");
            await process.StandardInput.FlushAsync();
            log.AppendLine("→ " + message.ToJsonString());

            using var cancel = new CancellationTokenSource(timeout);

            while (true)
            {
                var line = await process.StandardOutput.ReadLineAsync(cancel.Token) ?? throw new IOException($"The server closed stdout. stderr:\n{stderr}");

                if (line.Length == 0)
                    continue;

                var node = JsonNode.Parse(line);
                log.AppendLine("← " + (line.Length > 2000 ? line[..2000] + "…" : line));

                if (node?["id"]?.GetValueKind() == JsonValueKind.Number && node["id"]!.GetValue<int>() == id)
                    return node;
            }
        }

        var failures = 0;

        try
        {
            await Request("initialize", new JsonObject
            {
                ["protocolVersion"] = "2025-06-18",
                ["capabilities"] = new JsonObject(),
                ["clientInfo"] = new JsonObject { ["name"] = "claude-code", ["version"] = "2.0.0" }
            }, TimeSpan.FromSeconds(60));

            var initialized = new JsonObject { ["jsonrpc"] = "2.0", ["method"] = "notifications/initialized" };
            await process.StandardInput.WriteAsync(initialized.ToJsonString() + "\n");
            await process.StandardInput.FlushAsync();

            var calls = new (string Tool, JsonObject Arguments)[]
            {
                ("get_style", new JsonObject { ["recordingId"] = version.Id }),
                ("get_cursor", new JsonObject { ["recordingId"] = version.Id }),
                ("list_zooms", new JsonObject { ["recordingId"] = version.Id, ["previewMs"] = previewMs })
            };

            foreach (var (tool, arguments) in calls)
            {
                var response = await Request("tools/call", new JsonObject { ["name"] = tool, ["arguments"] = arguments }, TimeSpan.FromMinutes(2));
                var result = response["result"];
                var text = new StringBuilder();

                if (response["error"] is { } error)
                {
                    text.AppendLine("JSON-RPC error: " + error.ToJsonString());
                    failures++;
                }

                if (result?["isError"]?.GetValueKind() == JsonValueKind.True)
                    failures++;

                var image = 0;

                foreach (var block in result?["content"]?.AsArray() ?? [])
                {
                    if (block?["type"]?.ToString() == "text")
                        text.AppendLine(block["text"]?.ToString());
                    else if (block?["type"]?.ToString() == "image" && block["data"]?.ToString() is { } data)
                        File.WriteAllBytes(Path.Combine(output, $"{tool}-{++image}.png"), Convert.FromBase64String(data));
                }

                File.WriteAllText(Path.Combine(output, tool + ".txt"), text.ToString());
                Console.WriteLine($"{tool}: {(result?["isError"]?.GetValueKind() == JsonValueKind.True ? "error" : "ok")}, {image} image(s)\n{text}");
            }
        }
        finally
        {
            try
            {
                process.StandardInput.Close();
            }
            catch (IOException)
            {
            }

            if (!process.WaitForExit(10000))
                process.Kill(true);

            File.WriteAllText(Path.Combine(output, "jsonrpc.log"), log + "\n--- stderr ---\n" + stderr);
        }

        return failures == 0 ? 0 : 1;
    }

    #endregion

    private sealed class Options
    {
        private readonly Dictionary<string, string> _values = new(StringComparer.OrdinalIgnoreCase);

        public static Options Parse(string[] args)
        {
            var options = new Options();

            for (var i = 0; i < args.Length; i++)
            {
                if (!args[i].StartsWith("--", StringComparison.Ordinal) || i + 1 >= args.Length)
                    throw new ArgumentException($"Expected --name value, got '{args[i]}'.");

                options._values[args[i][2..]] = args[++i];
            }

            return options;
        }

        public string? Get(string name) => _values.TryGetValue(name, out var value) && value.Length > 0 ? value : null;

        public string Required(string name) => Get(name) ?? throw new ArgumentException($"--{name} is required.");
    }
}
