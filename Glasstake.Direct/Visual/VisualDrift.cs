using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Glasstake.Direct.Visual;

/// <summary>
/// A part of the window that visual drift ignores (a clock, the signed-in user's name, a date): either a box in frame
/// pixels relative to the window's top-left corner, or an element (<see cref="Element"/>) that the mask follows
/// wherever the layout puts it.
/// </summary>
/// <param name="Step">Only for this step id; null for every step.</param>
/// <param name="Name">What it hides, for the report ("clock").</param>
public sealed record VisualMask(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] int X,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] int Y,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] int Width,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] int Height,
    string? Step = null, string? Name = null)
{
    /// <summary>
    /// An element instead of pixels, in the shape of a shot list target (automation id, name, control type, window).
    /// Its bounds are recorded with every step frame (<see cref="StepFrame.Elements"/>), and the compare masks it
    /// where it was in the baseline frame and where it is in this run's frame. X, Y, Width and Height are not used.
    /// </summary>
    public Locator? Element { get; init; }

    /// <summary>
    /// Pixels added around the element on every side; negative shrinks it (hide a field's text, keep its border).
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Padding { get; init; }

    public bool AppliesTo(string stepId) => Step == null || string.Equals(Step, stepId, StringComparison.Ordinal);

    /// <summary>
    /// An element mask with a padding.
    /// </summary>
    public static VisualMask Of(Locator element, string? step = null, int padding = 0, string? name = null) =>
        new(0, 0, 0, 0, step, name) { Element = element, Padding = padding };

    /// <summary>
    /// Names the mask in reports and links the element bounds recorded with a frame to it: its name, else its locator
    /// (element masks), else its box.
    /// </summary>
    [JsonIgnore]
    public string Key => !string.IsNullOrWhiteSpace(Name) ? Name : Element is { } element
        ? element.ToString() + (string.IsNullOrEmpty(element.ClassName) ? "" : $" .{element.ClassName}")
        : $"{Width}×{Height} at {X},{Y}";

    /// <summary>
    /// What is wrong with the mask, or null: a pixel mask needs a size, an element mask an automation id, name or
    /// control type and no pixels.
    /// </summary>
    public string? Problem()
    {
        if (Element == null)
            return Width <= 0 || Height <= 0 || X < 0 || Y < 0 ? "x and y must be 0 or more, width and height more than 0" : null;

        if (string.IsNullOrEmpty(Element.AutomationId) && string.IsNullOrEmpty(Element.Name) && string.IsNullOrEmpty(Element.ControlType))
            return "element needs an automationId, name or controlType";

        if (X != 0 || Y != 0 || Width != 0 || Height != 0)
            return "use either element or x/y/width/height, not both";

        return Math.Abs(Padding) > 1000 ? "padding must be between -1000 and 1000 pixels" : null;
    }
}

public sealed record VisualOptions
{
    /// <summary>
    /// A step counts as changed when this percentage of the pixels in some small window area
    /// (<see cref="AreaSize"/>² pixels) changed. Local, not global: a new 16 px icon in a 1600 px window changes far
    /// less than 0.1 % of the window but all of its own area.
    /// </summary>
    public double Threshold { get; init; } = 3;

    /// <summary>
    /// Largest difference per color channel (0..255) that still counts as the same color.
    /// </summary>
    public int Tolerance { get; init; } = 16;

    /// <summary>
    /// Side of the square areas the <see cref="Threshold"/> applies to, in pixels.
    /// </summary>
    public int AreaSize { get; init; } = 16;

    public IReadOnlyList<VisualMask> Masks { get; init; } = [];

    /// <summary>
    /// Ignore the blinking text caret (<see cref="TextCaret"/>): mask the caret recorded with either frame, and treat a
    /// thin vertical line changed inside the focused text element as the caret. On by default.
    /// </summary>
    public bool IgnoreCaret { get; init; } = true;
}

public enum VisualStatus
{
    /// <summary>The step looks as in the baseline (masked parts and anti-aliasing noise aside).</summary>
    Unchanged,

    /// <summary>Some area of the window looks different.</summary>
    Changed,

    /// <summary>The window has a different size, so the frames cannot be compared pixel by pixel.</summary>
    SizeChanged,

    /// <summary>There is no baseline frame for the step (taken before step frames existed, or a new step).</summary>
    NoBaseline,

    /// <summary>This run has no frame for the step (it failed, was skipped, or the window was gone).</summary>
    NoFrame
}

/// <summary>
/// How two frames of one step differ.
/// </summary>
/// <param name="Score">Percentage of changed pixels in the worst area of <see cref="VisualOptions.AreaSize"/>² pixels (0..100).</param>
/// <param name="ChangedPixels">Pixels that differ beyond the tolerance and are not explained by anti-aliasing.</param>
/// <param name="Regions">Bounding boxes of the changed areas, in pixels of the current frame.</param>
public sealed record VisualComparison(VisualStatus Status, double Score, int ChangedPixels, IReadOnlyList<Box> Regions)
{
    /// <summary>
    /// The masks applied to this step and where they hid pixels; empty when none applied.
    /// </summary>
    public IReadOnlyList<MaskedArea> Masked { get; init; } = [];

    /// <summary>
    /// Element masks whose element was missing from a frame (or not recorded with it).
    /// </summary>
    public IReadOnlyList<string> MaskWarnings { get; init; } = [];

    [JsonIgnore]
    internal bool[]? ChangedMap { get; init; }

    [JsonIgnore]
    internal bool[]? MaskMap { get; init; }
}

/// <summary>
/// One step's visual drift.
/// </summary>
/// <param name="Diff">Diff picture (baseline left, the current frame with the changes marked right), relative to the
/// run folder; set for changed steps.</param>
/// <param name="Note">What was found, in words.</param>
public sealed record VisualStep(string StepId, VisualStatus Status, double Score, int ChangedPixels, IReadOnlyList<Box> Regions, string? Before, string? After, string? Diff, string Note)
{
    /// <summary>
    /// The masks applied to this step: where each hid pixels in the baseline frame and in this run's frame. Null when
    /// none applied.
    /// </summary>
    public IReadOnlyList<MaskedArea>? Masked { get; init; }

    /// <summary>
    /// Element masks whose element was not found in a frame (or whose bounds a frame did not record). Null when none.
    /// </summary>
    public IReadOnlyList<string>? Warnings { get; init; }
}

/// <summary>
/// Visual drift of a whole run against the baseline, step by step. Saved as <see cref="JsonFile"/> in the run folder.
/// </summary>
public sealed record VisualDriftReport(double Threshold, int Tolerance, IReadOnlyList<VisualMask> Masks, IReadOnlyList<VisualStep> Steps)
{
    public const string JsonFile = "visual.json";
    public const string DiffFolder = "visual";

    public VisualStep? this[string stepId] => Steps.FirstOrDefault(f => string.Equals(f.StepId, stepId, StringComparison.Ordinal));

    public int Count(VisualStatus status) => Steps.Count(c => c.Status == status);

    /// <summary>
    /// Every step's mask warnings, each prefixed with its step id.
    /// </summary>
    [JsonIgnore]
    public IReadOnlyList<string> MaskWarnings => Steps.SelectMany(s => (s.Warnings ?? []).Select(w => $"{s.StepId}: {w}")).ToList();

    public string Summary =>
        $"Looks: {Count(VisualStatus.Unchanged)} unchanged, {Count(VisualStatus.Changed)} changed, {Count(VisualStatus.SizeChanged)} with a new window size" +
        (Count(VisualStatus.NoBaseline) > 0 ? $", {Count(VisualStatus.NoBaseline)} without baseline frame" : "") +
        (Count(VisualStatus.NoFrame) > 0 ? $", {Count(VisualStatus.NoFrame)} without frame" : "") + ".";

    public void Save(string runFolder) =>
        File.WriteAllText(Path.Combine(runFolder, JsonFile), JsonSerializer.Serialize(this, ShotList.Json));
}

/// <summary>
/// Visual drift: compares the frame of every step with the baseline's, so a new icon, color or text counts as a change
/// even when every element is still found where it was. Tolerant of tiny rendering noise: a pixel only counts as
/// changed when its color differs beyond <see cref="VisualOptions.Tolerance"/> and is neither found nor blended from
/// the colors right around it in the other frame (anti-aliasing, a 1 px shift). A step changes when enough pixels of
/// one small area changed (<see cref="VisualOptions.Threshold"/>); whole-window percentages would miss a new icon.
/// </summary>
public static class VisualDrift
{
    /// <summary>
    /// Compares the step frames under <paramref name="runFolder"/> (its <c>steps/</c>) with those under
    /// <paramref name="baselineFolder"/> (e.g. a shot list's <c>baseline/</c>), writes a diff picture of every changed
    /// step to <c>&lt;runFolder&gt;/visual/</c> and the report to <c>&lt;runFolder&gt;/visual.json</c>.
    /// </summary>
    /// <param name="stepIds">The steps in report order (the shot list's); by default the baseline's, then new ones.</param>
    public static VisualDriftReport Check(string baselineFolder, string runFolder, VisualOptions? options = null, IEnumerable<string>? stepIds = null)
    {
        options ??= new VisualOptions();
        var baseline = StepFrames.Load(baselineFolder);
        var run = StepFrames.Load(runFolder);

        var ids = (stepIds ?? baseline.Frames.Select(s => s.StepId).Concat(run.Frames.Select(s => s.StepId))).Distinct(StringComparer.Ordinal).ToList();
        var steps = new List<VisualStep>();

        foreach (var id in ids)
            steps.Add(CheckStep(id, baseline, run, runFolder, baselineFolder, options));

        var report = new VisualDriftReport(options.Threshold, options.Tolerance, options.Masks, steps);
        Directory.CreateDirectory(runFolder);
        report.Save(runFolder);
        return report;
    }

    private static VisualStep CheckStep(string id, StepFrames baseline, StepFrames run, string runFolder, string baselineFolder, VisualOptions options)
    {
        var before = baseline[id];
        var after = run[id];
        var beforePath = before == null ? null : Path.GetRelativePath(runFolder, baseline.PathOf(before)).Replace('\\', '/');
        var afterPath = after == null ? null : Path.GetRelativePath(runFolder, run.PathOf(after)).Replace('\\', '/');

        if (before == null || !File.Exists(baseline.PathOf(before)))
            return new VisualStep(id, VisualStatus.NoBaseline, 0, 0, [], null, afterPath, null, "No baseline frame to compare with.");

        if (after == null || !File.Exists(run.PathOf(after)))
            return new VisualStep(id, VisualStatus.NoFrame, 0, 0, [], beforePath, null, null, "No frame in this run.");

        Picture a, b;

        try
        {
            a = baseline.Read(before);
            b = run.Read(after);
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or ArgumentException or InvalidOperationException or System.IO.FileFormatException)
        {
            return new VisualStep(id, VisualStatus.NoFrame, 0, 0, [], beforePath, afterPath, null, "A frame could not be read: " + ex.Message);
        }

        var comparison = Compare(a, b, options, id, before, after);
        string? diff = null;

        if (comparison.Status != VisualStatus.Unchanged)
        {
            diff = $"{VisualDriftReport.DiffFolder}/{StepFrames.FileNameOf(id)}";
            DiffPicture(a, b, comparison).Save(Path.Combine(runFolder, diff));
        }

        return new VisualStep(id, comparison.Status, comparison.Score, comparison.ChangedPixels, comparison.Regions, beforePath, afterPath, diff, Describe(comparison, a, b, options))
        {
            Masked = comparison.Masked.Count == 0 ? null : comparison.Masked,
            Warnings = comparison.MaskWarnings.Count == 0 ? null : comparison.MaskWarnings
        };
    }

    internal static string Describe(VisualComparison comparison, Picture before, Picture after, VisualOptions options) => comparison.Status switch
    {
        VisualStatus.SizeChanged => $"the window is {after.Width}×{after.Height} px instead of {before.Width}×{before.Height} px, so its look could not be compared",
        VisualStatus.Changed => $"looks different in {comparison.Regions.Count} {(comparison.Regions.Count == 1 ? "area" : "areas")} " +
                                $"({string.Join(", ", comparison.Regions.Take(3).Select(s => $"{s.Width}×{s.Height} at {s.X},{s.Y}"))}{(comparison.Regions.Count > 3 ? ", …" : "")}; " +
                                $"score {comparison.Score:0.#} %, threshold {options.Threshold:0.#} %)",
        _ => $"looks the same (score {comparison.Score:0.#} %)"
    };

    /// <summary>
    /// Compares two frames of the same step. <paramref name="stepId"/> picks the masks that apply; element masks take
    /// their element's bounds from what was recorded with each frame (<paramref name="beforeFrame"/>,
    /// <paramref name="afterFrame"/>).
    /// </summary>
    public static VisualComparison Compare(Picture before, Picture after, VisualOptions? options = null, string stepId = "", StepFrame? beforeFrame = null, StepFrame? afterFrame = null)
    {
        options ??= new VisualOptions();

        if (before.Width != after.Width || before.Height != after.Height)
            return new VisualComparison(VisualStatus.SizeChanged, 100, 0, [new Box(0, 0, after.Width, after.Height)]);

        var width = after.Width;
        var height = after.Height;
        var areas = new List<MaskedArea>();
        var warnings = new List<string>();
        var boxes = new List<Box>();

        foreach (var mask in options.Masks.Where(w => w.AppliesTo(stepId)))
        {
            var (area, hidden, warning) = ElementMasks.Resolve(mask, beforeFrame, afterFrame, width, height);
            areas.Add(area);
            boxes.AddRange(hidden);

            if (warning != null)
                warnings.Add(warning);
        }

        //The blinking caret: masked where either frame recorded it (listed once, like an element mask).
        if (options.IgnoreCaret && (beforeFrame?.Caret != null || afterFrame?.Caret != null))
        {
            var was = beforeFrame?.Caret is { } bc ? ElementMasks.Clip(TextCaret.Padded(bc), width, height) : null;
            var now = afterFrame?.Caret is { } ac ? ElementMasks.Clip(TextCaret.Padded(ac), width, height) : null;
            areas.Add(new MaskedArea(TextCaret.MaskName, was, now));

            if (was is { } w)
                boxes.Add(w);

            if (now is { } n && n != was)
                boxes.Add(n);
        }

        var masked = MaskMap(width, height, boxes);
        var changed = new bool[width * height];
        var count = 0;

        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var i = y * width + x;

            if (masked[i])
                continue;

            if (Distance(before.Pixels, i * 4, after.Pixels, i * 4) <= options.Tolerance)
                continue;

            //Anti-aliasing and 1 px shifts: each frame's color is still there (or blended) right around it in the other.
            if (Explained(after, x, y, before.Pixels, i * 4, options.Tolerance) && Explained(before, x, y, after.Pixels, i * 4, options.Tolerance))
                continue;

            changed[i] = true;
            count++;
        }

        //Apps without a Win32 caret (or a frame that did not record it): a thin line in the focused text field.
        if (options.IgnoreCaret && count > 0)
        {
            var fields = new[] { beforeFrame?.TextFocus, afterFrame?.TextFocus }.OfType<Box>().Distinct().ToList();
            var (lines, pixels) = TextCaret.RemoveNoise(changed, width, height, fields);

            foreach (var line in lines)
            {
                for (var y = line.Y; y < line.Y + line.Height; y++)
                for (var x = line.X; x < line.X + line.Width; x++)
                    masked[y * width + x] = true;

                areas.Add(new MaskedArea(TextCaret.MaskName, line, line));
            }

            count -= pixels;
        }

        var (score, regions) = Areas(changed, width, height, options);
        var status = score >= options.Threshold && count > 0 ? VisualStatus.Changed : VisualStatus.Unchanged;

        return new VisualComparison(status, Math.Round(score, 1), count, status == VisualStatus.Changed ? regions : [])
        {
            ChangedMap = changed,
            MaskMap = masked,
            Masked = areas,
            MaskWarnings = warnings
        };
    }

    private static bool[] MaskMap(int width, int height, IEnumerable<Box> masks)
    {
        var map = new bool[width * height];

        foreach (var mask in masks)
        {
            for (var y = Math.Max(0, mask.Y); y < Math.Min(height, mask.Y + mask.Height); y++)
            for (var x = Math.Max(0, mask.X); x < Math.Min(width, mask.X + mask.Width); x++)
                map[y * width + x] = true;
        }

        return map;
    }

    /// <summary>
    /// Largest per-channel difference of two BGRA pixels.
    /// </summary>
    private static int Distance(byte[] a, int i, byte[] b, int j) =>
        Math.Max(Math.Abs(a[i] - b[j]), Math.Max(Math.Abs(a[i + 1] - b[j + 1]), Math.Abs(a[i + 2] - b[j + 2])));

    /// <summary>
    /// True when the color at <paramref name="pixels"/>[<paramref name="i"/>] is, within the tolerance, one of the colors
    /// of <paramref name="frame"/> in the 3×3 pixels around (x, y), or a blend of two of them (an anti-aliased edge).
    /// </summary>
    private static bool Explained(Picture frame, int x, int y, byte[] pixels, int i, int tolerance)
    {
        Span<int> around = stackalloc int[9];
        var n = 0;

        for (var dy = -1; dy <= 1; dy++)
        for (var dx = -1; dx <= 1; dx++)
        {
            var xx = x + dx;
            var yy = y + dy;

            if (xx < 0 || yy < 0 || xx >= frame.Width || yy >= frame.Height)
                continue;

            var j = (yy * frame.Width + xx) * 4;

            if (Distance(frame.Pixels, j, pixels, i) <= tolerance)
                return true;

            around[n++] = j;
        }

        for (var p = 0; p < n; p++)
        for (var q = p + 1; q < n; q++)
        {
            if (OnSegment(frame.Pixels, around[p], around[q], pixels, i, tolerance))
                return true;
        }

        return false;
    }

    /// <summary>
    /// True when color c lies, within the tolerance per channel, on the line between colors a and b.
    /// </summary>
    private static bool OnSegment(byte[] frame, int a, int b, byte[] pixels, int c, int tolerance)
    {
        double d0 = frame[b] - frame[a], d1 = frame[b + 1] - frame[a + 1], d2 = frame[b + 2] - frame[a + 2];
        var length = d0 * d0 + d1 * d1 + d2 * d2;

        //Two (almost) equal colors blend to the same color, which the direct check covered.
        if (length < tolerance * tolerance)
            return false;

        var t = Math.Clamp(((pixels[c] - frame[a]) * d0 + (pixels[c + 1] - frame[a + 1]) * d1 + (pixels[c + 2] - frame[a + 2]) * d2) / length, 0, 1);

        return Math.Abs(frame[a] + t * d0 - pixels[c]) <= tolerance &&
               Math.Abs(frame[a + 1] + t * d1 - pixels[c + 1]) <= tolerance &&
               Math.Abs(frame[a + 2] + t * d2 - pixels[c + 2]) <= tolerance;
    }

    /// <summary>
    /// The worst area's share of changed pixels (percent) and the changed regions. Areas of AreaSize² pixels are
    /// looked at every AreaSize/2 pixels, so a small change never splits across areas unnoticed.
    /// </summary>
    private static (double Score, IReadOnlyList<Box> Regions) Areas(bool[] changed, int width, int height, VisualOptions options)
    {
        var size = Math.Max(2, options.AreaSize);
        var cell = size / 2;
        var columns = (width + cell - 1) / cell;
        var rows = (height + cell - 1) / cell;

        //Changed pixels per cell (AreaSize/2 square); an area is 2×2 cells.
        var cells = new int[columns * rows];

        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            if (changed[y * width + x])
                cells[y / cell * columns + x / cell]++;
        }

        var area = (double)size * size;
        var best = 0.0;
        var hot = new bool[columns * rows];

        for (var r = 0; r < Math.Max(1, rows - 1); r++)
        for (var c = 0; c < Math.Max(1, columns - 1); c++)
        {
            var sum = 0;

            for (var dr = 0; dr < 2 && r + dr < rows; dr++)
            for (var dc = 0; dc < 2 && c + dc < columns; dc++)
                sum += cells[(r + dr) * columns + c + dc];

            var share = sum / area * 100;
            best = Math.Max(best, share);

            if (share < options.Threshold || sum == 0)
                continue;

            for (var dr = 0; dr < 2 && r + dr < rows; dr++)
            for (var dc = 0; dc < 2 && c + dc < columns; dc++)
            {
                if (cells[(r + dr) * columns + c + dc] > 0)
                    hot[(r + dr) * columns + c + dc] = true;
            }
        }

        //Neighboring hot cells form one region: the box around their changed pixels.
        var regions = new List<Box>();
        var seen = new bool[hot.Length];
        var stack = new Stack<int>();

        for (var start = 0; start < hot.Length; start++)
        {
            if (!hot[start] || seen[start])
                continue;

            int left = int.MaxValue, top = int.MaxValue, right = -1, bottom = -1;
            stack.Push(start);
            seen[start] = true;

            while (stack.Count > 0)
            {
                var index = stack.Pop();
                var cr = index / columns;
                var cc = index % columns;

                for (var y = cr * cell; y < Math.Min(height, (cr + 1) * cell); y++)
                for (var x = cc * cell; x < Math.Min(width, (cc + 1) * cell); x++)
                {
                    if (!changed[y * width + x])
                        continue;

                    left = Math.Min(left, x);
                    top = Math.Min(top, y);
                    right = Math.Max(right, x);
                    bottom = Math.Max(bottom, y);
                }

                for (var dr = -1; dr <= 1; dr++)
                for (var dc = -1; dc <= 1; dc++)
                {
                    var nr = cr + dr;
                    var nc = cc + dc;

                    if (nr < 0 || nc < 0 || nr >= rows || nc >= columns)
                        continue;

                    var next = nr * columns + nc;

                    if (hot[next] && !seen[next])
                    {
                        seen[next] = true;
                        stack.Push(next);
                    }
                }
            }

            if (right >= 0)
                regions.Add(new Box(left, top, right - left + 1, bottom - top + 1));
        }

        return (best, regions.OrderByDescending(o => o.Width * o.Height).ToList());
    }

    /// <summary>
    /// The baseline frame on the left, the current frame on the right: faded, changed pixels in magenta, changed regions
    /// framed in red, masked parts hatched in blue on both sides. Frames of different sizes are put side by side as they
    /// are.
    /// </summary>
    public static Picture DiffPicture(Picture before, Picture after, VisualComparison comparison)
    {
        const int gap = 8;
        var width = before.Width + gap + after.Width;
        var height = Math.Max(before.Height, after.Height);
        var picture = Picture.Filled(width, height, 0x16, 0x16, 0x1A);

        for (var y = 0; y < before.Height; y++)
            Array.Copy(before.Pixels, y * before.Width * 4, picture.Pixels, (y * width) * 4, before.Width * 4);

        //Masks only exist for frames of one size, so the map fits the baseline frame too.
        if (comparison.MaskMap is { } mask && mask.Length == before.Width * before.Height)
        {
            for (var y = 0; y < before.Height; y++)
            for (var x = 0; x < before.Width; x++)
            {
                if (mask[y * before.Width + x])
                    Hatch(picture, x, y, x, y, before[x, y]);
            }
        }

        var offset = before.Width + gap;

        for (var y = 0; y < after.Height; y++)
        for (var x = 0; x < after.Width; x++)
        {
            var i = y * after.Width + x;
            var (r, g, b) = after[x, y];

            if (comparison.ChangedMap?[i] == true)
                picture.Set(offset + x, y, 255, 0, 255);
            else if (comparison.MaskMap?[i] == true)
                Hatch(picture, offset + x, y, x, y, (r, g, b));
            else
                picture.Set(offset + x, y, Fade(r), Fade(g), Fade(b));
        }

        if (comparison.Status == VisualStatus.Changed)
        {
            foreach (var region in comparison.Regions)
                Outline(picture, offset + region.X - 2, region.Y - 2, region.Width + 4, region.Height + 4, offset, after.Width);
        }

        return picture;
    }

    /// <summary>
    /// A masked pixel: tinted blue, with diagonal stripes every 8 pixels (counted in frame pixels, so both sides match).
    /// </summary>
    private static void Hatch(Picture picture, int px, int py, int x, int y, (byte R, byte G, byte B) color)
    {
        if ((x + y) % 8 < 2)
            picture.Set(px, py, 40, 90, 200);
        else
            picture.Set(px, py, (byte)(color.R / 3 + 20), (byte)(color.G / 3 + 60), (byte)(color.B / 3 + 150));
    }

    /// <summary>
    /// Toward light gray, so the marks stand out on dark and light apps alike.
    /// </summary>
    private static byte Fade(byte value) => (byte)(value * 0.35 + 150);

    private static void Outline(Picture picture, int x, int y, int width, int height, int minX, int panelWidth)
    {
        var maxX = minX + panelWidth;

        for (var t = 0; t < 2; t++)
        {
            for (var xx = Math.Max(minX, x); xx < Math.Min(maxX, x + width); xx++)
            {
                SetSafe(picture, xx, y + t);
                SetSafe(picture, xx, y + height - 1 - t);
            }

            for (var yy = y; yy < y + height; yy++)
            {
                if (x + t >= minX && x + t < maxX)
                    SetSafe(picture, x + t, yy);

                if (x + width - 1 - t >= minX && x + width - 1 - t < maxX)
                    SetSafe(picture, x + width - 1 - t, yy);
            }
        }
    }

    private static void SetSafe(Picture picture, int x, int y)
    {
        if (x >= 0 && y >= 0 && x < picture.Width && y < picture.Height)
            picture.Set(x, y, 0xEF, 0x44, 0x44);
    }
}
