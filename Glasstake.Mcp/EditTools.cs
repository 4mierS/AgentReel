using System.ComponentModel;
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Media;
using Glasstake.Direct;
using Glasstake.Editing;
using Glasstake.Editing.Shots;
using Glasstake.Editing.Style;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Glasstake.Core;

namespace Glasstake.Mcp;

/// <summary>
/// Editing tools. An edit never changes its input: it saves a new recording and returns its id, so the user can
/// compare both and keep or drop the edit.
/// </summary>
[McpServerToolType]
public sealed class EditTools(RecordingSession session)
{
    [McpServerTool(Name = "trim"), Description("Keeps only the time range startMs to endMs of a recording, frame accurate. Saves the result as a new recording and returns its id; the original stays unchanged. Find the range with get_contact_sheet first.")]
    public async Task<RecordingInfo> Trim(
        [Description("Recording id. Default: the newest recording, also one the user made in Glasstake Studio.")] string? recordingId = null,
        [Description("Start of the part to keep, in milliseconds from the start.")] int startMs = 0,
        [Description("End of the part to keep, in milliseconds from the start. Default: the end of the recording.")] int? endMs = null)
    {
        var project = session.Get(recordingId);
        var end = EndOf(project, startMs, endMs);

        var frames = Timeline.Trim(project.Frames, startMs, end);
        var edited = await session.DeriveAsync(project, frames, Record("trim", $"Trimmed to {Clock(startMs)} – {Clock(end)}", Timeline.Spans(frames, startMs)));
        return RecorderTools.Describe(edited, session);
    }

    [McpServerTool(Name = "optimize"), Description("Makes a recording shorter: folds repeated frames and short flickers that return to the previous image (a blinking caret) into one hold, cuts long idle holds such as waiting for an agent or a page load, and can speed everything up. Saves the result as a new recording; the original stays unchanged. The result lists every shortened pause, so check them with get_contact_sheet.")]
    public async Task<OptimizeInfo> Optimize(
        [Description("Recording id. Default: the newest recording, also one the user made in Glasstake Studio.")] string? recordingId = null,
        [Description("Fold A-B-A flickers whose middle frame shows at most this many milliseconds. 0 folds only exact repeats.")] int maxFlickerMs = 1000,
        [Description("No frame is held longer than this many milliseconds, after the speed change. 0 keeps every pause.")] int maxPauseMs = 1500,
        [Description("Playback speed factor, 0.25 to 8. 2 plays twice as fast.")] double speed = 1,
        CancellationToken cancellationToken = default)
    {
        var project = session.Get(recordingId);

        if (maxFlickerMs < 0)
            throw new McpException("maxFlickerMs must not be negative.");

        if (maxPauseMs < 0)
            throw new McpException("maxPauseMs must not be negative.");

        if (speed is < 0.25 or > 8)
            throw new McpException("speed must be between 0.25 and 8.");

        var pixels = new FramePixels();
        var folded = await Task.Run(() => Timeline.Fold(project.Frames, (a, b) =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            return pixels.Same(a.Path, b.Path);
        }, maxFlickerMs), cancellationToken);

        var (retimed, shortened) = Timeline.Retime(folded, speed, maxPauseMs > 0 ? maxPauseMs : null);
        var description = $"Optimized: {project.Frames.Count - folded.Count} repeated frames folded, {shortened.Count} pauses shortened" + (speed != 1 ? $", {speed.ToString(CultureInfo.InvariantCulture)}x speed" : "");
        var edited = await session.DeriveAsync(project, retimed, Record("optimize", description, Timeline.Spans(folded)));

        return new OptimizeInfo(RecorderTools.Describe(edited, session), Timeline.Duration(project.Frames), project.Frames.Count, project.Frames.Count - folded.Count,
            shortened.Select(s => new ShortenedPause(s.StartMs, s.FromMs, s.ToMs)).ToList());
    }

    [McpServerTool(Name = "add_caption"), Description("Burns a text caption into the frames shown from startMs to endMs. Saves the result as a new recording; the original stays unchanged (the user reviews it with request_review). Style values not given come from the brand (set_style with editBrand), else the defaults. Check the result with get_preview.")]
    public async Task<RecordingInfo> AddCaption(
        [Description("The caption. Long text wraps, line breaks are kept.")] string text,
        [Description("Recording id. Default: the newest recording, also one the user made in Glasstake Studio.")] string? recordingId = null,
        [Description("Start of the caption, in milliseconds from the start.")] int startMs = 0,
        [Description("End of the caption, in milliseconds from the start. Default: the end of the recording.")] int? endMs = null,
        [Description("One of: top, center, bottom. x and y override it.")] string position = "bottom",
        [Description("Font size in pixels of the recording. Default: the brand's, else about 1/22 of its height.")] double? fontSize = null,
        [Description("Text color as #RRGGBB, #AARRGGBB or a name like white. Default: the brand's, else white.")] string? textColor = null,
        [Description("Box color behind the text as #RRGGBB, #AARRGGBB or a name. #00000000 for no box. Default: the brand's, else black at 70 %.")] string? backgroundColor = null,
        [Description("Font family, like Segoe UI, Arial or Consolas. Default: the brand's, else Segoe UI.")] string? font = null,
        [Description("What is behind the text: box (default), shadow (no box, a soft shadow under the letters) or none.")] string? backdrop = null,
        [Description("Free position: the caption's center as a fraction of the width, 0 (left) to 1 (right). Default: centered.")] double? x = null,
        [Description("Free position: the caption's center as a fraction of the height, 0 (top) to 1 (bottom). Default: from position.")] double? y = null,
        [Description("Fade in over this many milliseconds (0 to 5000).")] int? fadeInMs = null,
        [Description("Fade out over this many milliseconds (0 to 5000).")] int? fadeOutMs = null,
        [Description("For a recording filmed from a shot list: anchor the caption to this step instead of startMs/endMs. It is saved with the shot list, so reshoot puts it on the same step of every new take, with its style.")] string? stepId = null,
        [Description("With stepId: start this many milliseconds into the step.")] int stepOffsetMs = 0,
        [Description("With stepId: show for this many milliseconds. Default: until the end of the step (or of endStepId).")] int? stepDurationMs = null,
        [Description("With stepId: show until the end of this later step.")] string? endStepId = null)
    {
        if (string.IsNullOrWhiteSpace(text))
            throw new McpException("text must not be empty.");

        if (fontSize is <= 0 or > 500)
            throw new McpException("fontSize must be between 0 and 500.");

        var captionPosition = ParseEnum<CaptionPosition>(position, nameof(position));
        var style = StyleOf(font: font, textColor: textColor, boxColor: backgroundColor, backdrop: backdrop, x: x, y: y, fadeInMs: fadeInMs, fadeOutMs: fadeOutMs);

        if (stepId != null)
        {
            var anchored = new AnchoredEdit(AnchoredEdit.NewId(), AnchorKind.Caption, Anchor(stepId, stepOffsetMs, stepDurationMs, endStepId), text, captionPosition, FontSize: fontSize, Style: style);
            return await DrawAnchoredAsync(recordingId, anchored, "add_caption", "caption", text);
        }

        var captionStyle = OverlayStyle.Merge(fontSize == null ? null : new OverlayStyle(FontSize: fontSize), style);
        return await DrawItemAsync(recordingId, startMs, endMs, (start, end) => new CaptionItem(Guid.NewGuid(), start, end, text, captionPosition, captionStyle), "add_caption", "caption", text);
    }

    [McpServerTool(Name = "add_highlight"), Description("Draws a rectangle or ellipse around an area in the frames shown from startMs to endMs, optionally darkening everything else. Coordinates are pixels of the recording (see width and height of the recording; get_preview may show it scaled down). Saves the result as a new recording; the original stays unchanged. Style values not given come from the brand, else the defaults.")]
    public async Task<RecordingInfo> AddHighlight(
        [Description("Left edge of the area, in pixels of the recording. Not needed with followElement.")] int? x = null,
        [Description("Top edge of the area, in pixels of the recording.")] int? y = null,
        [Description("Width of the area in pixels.")] int? width = null,
        [Description("Height of the area in pixels.")] int? height = null,
        [Description("Recording id. Default: the newest recording, also one the user made in Glasstake Studio.")] string? recordingId = null,
        [Description("Start of the highlight, in milliseconds from the start.")] int startMs = 0,
        [Description("End of the highlight, in milliseconds from the start. Default: the end of the recording.")] int? endMs = null,
        [Description("One of: rectangle, ellipse.")] string shape = "rectangle",
        [Description("Outline color as #RRGGBB, #AARRGGBB or a name like red. Default: the brand's, else red.")] string? color = null,
        [Description("Outline thickness in pixels. 0 draws no outline. Default: the brand's, else 4.")] double? thickness = null,
        [Description("Darken everything outside the area.")] bool dimOutside = false,
        [Description("With dimOutside: how dark, 0 (not at all) to 1 (black). Default: the brand's, else 0.5.")] double? dim = null,
        [Description("Fade in over this many milliseconds (0 to 5000).")] int? fadeInMs = null,
        [Description("Fade out over this many milliseconds (0 to 5000).")] int? fadeOutMs = null,
        [Description("For a recording filmed from a shot list: anchor the highlight to this step instead of startMs/endMs. It is saved with the shot list, so reshoot puts it on the same step of every new take.")] string? stepId = null,
        [Description("With stepId: start this many milliseconds into the step.")] int stepOffsetMs = 0,
        [Description("With stepId: show for this many milliseconds. Default: until the end of the step (or of endStepId).")] int? stepDurationMs = null,
        [Description("With stepId: show until the end of this later step.")] string? endStepId = null,
        [Description("With stepId: highlight the step's element (the button it clicks …) instead of x/y/width/height; after a reshoot the highlight follows the element if it moved.")] bool followElement = false,
        [Description("With followElement: pixels added around the element.")] int padding = 6)
    {
        var project = session.Get(recordingId);

        if (thickness is < 0 or > 100)
            throw new McpException("thickness must be between 0 and 100.");

        if (thickness == 0 && !dimOutside)
            throw new McpException("With thickness 0 and dimOutside false nothing would be drawn.");

        var highlightShape = ParseEnum<HighlightShape>(shape, nameof(shape));
        var style = StyleOf(color: color, dim: dim, fadeInMs: fadeInMs, fadeOutMs: fadeOutMs);

        //Without a thickness here or in the brand, highlights of this tool keep their 4 pixels.
        var outline = thickness ?? (StyleLocation.OverlaysOf(project)?.Thickness == null ? 4 : null);

        if (followElement && stepId == null)
            throw new McpException("followElement needs stepId: the element is the one that step works on.");

        if (stepId != null)
        {
            Box? area = followElement ? null : Area(project, x, y, width, height);
            var anchored = new AnchoredEdit(AnchoredEdit.NewId(), AnchorKind.Highlight, Anchor(stepId, stepOffsetMs, stepDurationMs, endStepId), Area: area, FollowElement: followElement,
                Padding: Math.Clamp(padding, 0, 200), Shape: highlightShape, DimOutside: dimOutside, Thickness: outline, Style: style);

            return await DrawAnchoredAsync(RecordingSession.IdOf(project), anchored, "add_highlight", "highlight", null);
        }

        var fixedArea = Area(project, x, y, width, height);
        var highlightStyle = OverlayStyle.Merge(outline == null ? null : new OverlayStyle(Thickness: outline), style);
        return await DrawItemAsync(RecordingSession.IdOf(project), startMs, endMs,
            (start, end) => new HighlightItem(Guid.NewGuid(), start, end, new Rect(fixedArea.X, fixedArea.Y, fixedArea.Width, fixedArea.Height), highlightShape, dimOutside, highlightStyle),
            "add_highlight", "highlight", $"{shape.ToLowerInvariant()} at {fixedArea.X}, {fixedArea.Y}, {fixedArea.Width}x{fixedArea.Height}");
    }

    #region A3: arrows and number badges

    [McpServerTool(Name = "add_arrow"), Description("Draws an arrow that points at an area or, for a filmed shot list, at a step's element (followElement), in the frames shown from startMs to endMs. The tail sits at fromX/fromY (fractions of the frame) or beside the target. Saves the result as a new recording; the original stays unchanged (the user reviews it with request_review). With stepId it is saved with the shot list and follows the element after a reshoot.")]
    public async Task<RecordingInfo> AddArrow(
        [Description("Left edge of the target area, in pixels of the recording. Not needed with followElement.")] int? x = null,
        [Description("Top edge of the target area, in pixels.")] int? y = null,
        [Description("Width of the target area in pixels.")] int? width = null,
        [Description("Height of the target area in pixels.")] int? height = null,
        [Description("Where the arrow starts, as a fraction of the frame width (0 left, 1 right). Default: beside the target, toward the middle.")] double? fromX = null,
        [Description("Where the arrow starts, as a fraction of the frame height (0 top, 1 bottom).")] double? fromY = null,
        [Description("Recording id. Default: the newest recording, also one the user made in Glasstake Studio.")] string? recordingId = null,
        [Description("Start, in milliseconds from the start.")] int startMs = 0,
        [Description("End, in milliseconds from the start. Default: the end of the recording.")] int? endMs = null,
        [Description("Color as #RRGGBB or a name. Default: the brand's, else red.")] string? color = null,
        [Description("Line thickness in pixels, up to 100. Default: the brand's, else about 1/180 of the height.")] double? thickness = null,
        [Description("Fade in over this many milliseconds (0 to 5000).")] int? fadeInMs = null,
        [Description("Fade out over this many milliseconds (0 to 5000).")] int? fadeOutMs = null,
        [Description("For a recording filmed from a shot list: anchor the arrow to this step instead of startMs/endMs.")] string? stepId = null,
        [Description("With stepId: start this many milliseconds into the step.")] int stepOffsetMs = 0,
        [Description("With stepId: show for this many milliseconds. Default: until the end of the step (or of endStepId).")] int? stepDurationMs = null,
        [Description("With stepId: show until the end of this later step.")] string? endStepId = null,
        [Description("With stepId: point at the step's element; after a reshoot the arrow follows it.")] bool followElement = false,
        [Description("With followElement: pixels added around the element.")] int padding = 6)
    {
        if (thickness is <= 0 or > 100)
            throw new McpException("thickness must be more than 0 and at most 100.");

        if (fromX == null != (fromY == null))
            throw new McpException("Give both fromX and fromY, or neither.");

        var style = StyleOf(color: color, thickness: thickness, x: fromX, y: fromY, fadeInMs: fadeInMs, fadeOutMs: fadeOutMs);
        return await AddMarkAsync(AnchorKind.Arrow, null, style, x, y, width, height, recordingId, startMs, endMs, stepId, stepOffsetMs, stepDurationMs, endStepId, followElement, padding);
    }

    [McpServerTool(Name = "add_badge"), Description("Puts a round number badge (1, 2 … or up to 3 characters) on the top left corner of an area or, for a filmed shot list, of a step's element (followElement), in the frames shown from startMs to endMs. Saves the result as a new recording; the original stays unchanged (the user reviews it with request_review). With stepId it is saved with the shot list and follows the element after a reshoot.")]
    public async Task<RecordingInfo> AddBadge(
        [Description("The label: a number or up to 3 characters.")] string text,
        [Description("Left edge of the target area, in pixels of the recording. Not needed with followElement.")] int? x = null,
        [Description("Top edge of the target area, in pixels.")] int? y = null,
        [Description("Width of the target area in pixels.")] int? width = null,
        [Description("Height of the target area in pixels.")] int? height = null,
        [Description("Recording id. Default: the newest recording, also one the user made in Glasstake Studio.")] string? recordingId = null,
        [Description("Start, in milliseconds from the start.")] int startMs = 0,
        [Description("End, in milliseconds from the start. Default: the end of the recording.")] int? endMs = null,
        [Description("Badge color as #RRGGBB or a name. Default: the brand's, else red. The label is white or black, whichever reads better.")] string? color = null,
        [Description("Label size in pixels; the badge is about twice as wide. Default: the brand's caption size, else about 1/32 of the height.")] double? fontSize = null,
        [Description("Fade in over this many milliseconds (0 to 5000).")] int? fadeInMs = null,
        [Description("Fade out over this many milliseconds (0 to 5000).")] int? fadeOutMs = null,
        [Description("For a recording filmed from a shot list: anchor the badge to this step instead of startMs/endMs.")] string? stepId = null,
        [Description("With stepId: start this many milliseconds into the step.")] int stepOffsetMs = 0,
        [Description("With stepId: show for this many milliseconds. Default: until the end of the step (or of endStepId).")] int? stepDurationMs = null,
        [Description("With stepId: show until the end of this later step.")] string? endStepId = null,
        [Description("With stepId: put the badge on the step's element; after a reshoot it follows it.")] bool followElement = false,
        [Description("With followElement: pixels added around the element.")] int padding = 6)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Trim().Length > OverlayItems.MaxBadgeText)
            throw new McpException($"text must be 1 to {OverlayItems.MaxBadgeText} characters, like 1 or 2a.");

        var style = StyleOf(color: color, fontSize: fontSize, fadeInMs: fadeInMs, fadeOutMs: fadeOutMs);
        return await AddMarkAsync(AnchorKind.Badge, text.Trim(), style, x, y, width, height, recordingId, startMs, endMs, stepId, stepOffsetMs, stepDurationMs, endStepId, followElement, padding);
    }

    private async Task<RecordingInfo> AddMarkAsync(AnchorKind kind, string? text, OverlayStyle? style, int? x, int? y, int? width, int? height, string? recordingId, int startMs, int? endMs,
        string? stepId, int stepOffsetMs, int? stepDurationMs, string? endStepId, bool followElement, int padding)
    {
        var project = session.Get(recordingId);
        var name = kind.ToString().ToLowerInvariant();
        var tool = "add_" + name;

        if (followElement && stepId == null)
            throw new McpException("followElement needs stepId: the element is the one that step works on.");

        if (stepId != null)
        {
            Box? area = followElement ? null : Area(project, x, y, width, height);
            var anchored = new AnchoredEdit(AnchoredEdit.NewId(), kind, Anchor(stepId, stepOffsetMs, stepDurationMs, endStepId), text, Area: area, FollowElement: followElement,
                Padding: Math.Clamp(padding, 0, 200), Style: style);

            return await DrawAnchoredAsync(RecordingSession.IdOf(project), anchored, tool, name, kind == AnchorKind.Badge ? text : null);
        }

        var fixedArea = Area(project, x, y, width, height);
        var rect = new Rect(fixedArea.X, fixedArea.Y, fixedArea.Width, fixedArea.Height);
        return await DrawItemAsync(RecordingSession.IdOf(project), startMs, endMs,
            (start, end) => kind == AnchorKind.Badge ? new BadgeItem(Guid.NewGuid(), start, end, rect, text!, style) : new ArrowItem(Guid.NewGuid(), start, end, rect, style),
            tool, name, kind == AnchorKind.Badge ? text! : $"to {fixedArea.X}, {fixedArea.Y}, {fixedArea.Width}x{fixedArea.Height}");
    }

    /// <summary>
    /// An overlay style from tool parameters; null when none is given. Bad values become an <see cref="McpException"/>.
    /// </summary>
    internal static OverlayStyle? StyleOf(string? font = null, double? fontSize = null, string? textColor = null, string? boxColor = null, string? backdrop = null, double? x = null, double? y = null,
        string? color = null, double? thickness = null, double? dim = null, int? fadeInMs = null, int? fadeOutMs = null)
    {
        CaptionBackdrop? parsed = backdrop == null ? null : ParseEnum<CaptionBackdrop>(backdrop.Trim(), nameof(backdrop));

        try
        {
            return new OverlayStyle(font, fontSize, textColor, boxColor, parsed, x, y, color, thickness, dim, fadeInMs, fadeOutMs).Validate();
        }
        catch (ArgumentException ex)
        {
            throw new McpException(ex.Message);
        }
    }

    #endregion

    private static Box Area(Recording project, int? x, int? y, int? width, int? height)
    {
        if (x is not { } left || y is not { } top || width is not { } w || height is not { } h)
            throw new McpException("Give x, y, width and height of the area (or stepId with followElement).");

        if (w <= 0 || h <= 0)
            throw new McpException("width and height must be positive.");

        if (left >= project.Width || top >= project.Height || left + w <= 0 || top + h <= 0)
            throw new McpException($"The area lies outside the recording ({project.Width}x{project.Height} pixels).");

        return new Box(left, top, w, h);
    }

    private static StepAnchor Anchor(string stepId, int offsetMs, int? durationMs, string? endStepId)
    {
        if (string.IsNullOrWhiteSpace(stepId))
            throw new McpException("stepId must not be empty.");

        if (offsetMs < 0 || durationMs is <= 0)
            throw new McpException("stepOffsetMs must not be negative and stepDurationMs must be positive.");

        return new StepAnchor(stepId.Trim(), offsetMs, durationMs, string.IsNullOrWhiteSpace(endStepId) ? null : endStepId.Trim());
    }

    /// <summary>
    /// Places an anchored edit in the recording's take, draws it like a timed one (with the brand's overlay style) and
    /// saves it with the shot list, so every reshoot gets it.
    /// </summary>
    private async Task<RecordingInfo> DrawAnchoredAsync(string? recordingId, AnchoredEdit anchored, string tool, string kind, string? label)
    {
        var project = session.Get(recordingId);
        var (original, take) = ShotTools.TakeOf(project);
        var resolution = Anchors.Resolve([anchored], take, original.Duration, original.Width, original.Height);

        if (resolution.Dropped.FirstOrDefault() is { } dropped)
            throw new McpException($"The edit cannot be placed: {dropped.Reason}.");

        var placed = resolution.Placed[0];
        var range = Takes.InRecording(project, original, placed.StartMs, placed.EndMs)
            ?? throw new McpException($"Step \"{anchored.At.StepId}\" was cut from '{project.Id}'. Anchor it on a version that still shows the step.");

        var area = placed.Area ?? Rect.Empty;
        var what = anchored.Kind == AnchorKind.Highlight ? anchored.Shape.ToString().ToLowerInvariant() : "area";
        var result = await DrawItemAsync(project.Id, range.StartMs, range.EndMs, (start, end) => new AnchoredOverlayItem(Guid.NewGuid(), start, end, anchored, placed.Area), tool, kind,
            label ?? $"{what} at {(int)area.X}, {(int)area.Y}, {(int)area.Width}x{(int)area.Height} on step {anchored.At.StepId}");

        ShotTools.Remember(take, anchored);
        return result;
    }

    /// <summary>
    /// Saves a copy of the recording with the overlay <paramref name="make"/> gives for the range (in its time), drawn
    /// with the brand's overlay style. A fading overlay changes its opacity every few frames.
    /// </summary>
    private async Task<RecordingInfo> DrawItemAsync(string? recordingId, int startMs, int? endMs, Func<int, int, OverlayItem> make, string tool, string kind, string label)
    {
        var project = session.Get(recordingId);
        var end = EndOf(project, startMs, endMs);
        var item = make(startMs, end);
        var brand = StyleLocation.OverlaysOf(project);

        if (item.Fade(brand) is (<= 0, <= 0))
            return await DrawAsync(project.Id, startMs, end, item.Drawing(project.Width, project.Height, brand), tool, kind, label);

        var plan = EditDocument.Plan(Clips.FromFrames(project.Frames), new EditState([], [item]), project.Width, project.Height, brand);
        var description = $"{char.ToUpperInvariant(kind[0])}{kind[1..]} \"{label}\" from {Clock(startMs)} to {Clock(end)}";
        var edit = Record(tool, description, plan.Record.Sources) with { Marks = [new EditMark(kind, startMs, end, label)] };

        try
        {
            var edited = await session.DeriveAsync(project, plan.Frames, edit, p =>
            {
                foreach (var (first, count, draw) in plan.Draws)
                    Overlay.Apply(p.Frames.Skip(first).Take(count).Select(s => s.Path), draw);
            });

            return RecorderTools.Describe(edited, session);
        }
        catch (InvalidOperationException ex)
        {
            throw new McpException(ex.Message, ex);
        }
    }

    [McpServerTool(Name = "get_contact_sheet", ReadOnly = true), Description("Returns one PNG with evenly spaced frames of a recording in a grid, each labeled with its frame index and time, plus the same list as text. Use it to see a whole recording at once and to find the times for trim; zoom in with startMs/endMs or a single frame with get_preview.")]
    public IEnumerable<ContentBlock> GetContactSheet(
        [Description("Recording id. Default: the newest recording, also one the user made in Glasstake Studio.")] string? recordingId = null,
        [Description("Number of frames to show, 1 to 48. Fewer are shown if the range has fewer distinct frames.")] int count = 12,
        [Description("Tiles per row.")] int columns = 4,
        [Description("Width of each tile in pixels, 80 to 640.")] int tileWidth = 320,
        [Description("Start of the range to sample, in milliseconds. Default: 0.")] int startMs = 0,
        [Description("End of the range to sample, in milliseconds. Default: the end of the recording.")] int? endMs = null)
    {
        var project = session.Get(recordingId);

        if (project.Frames.Count == 0)
            throw new McpException("The recording has no frames.");

        if (count is < 1 or > 48)
            throw new McpException("count must be between 1 and 48.");

        if (tileWidth is < 80 or > 640)
            throw new McpException("tileWidth must be between 80 and 640.");

        var end = EndOf(project, startMs, endMs);

        var indexes = Timeline.Sample(project.Frames, count, startMs, end);
        var tiles = new List<SheetTile>();
        var text = new StringBuilder($"{RecordingSession.IdOf(project)}: {project.Frames.Count} frames, {Timeline.Duration(project.Frames)} ms. Shown (frame: visible from, for):");

        foreach (var index in indexes)
        {
            var start = Timeline.StartOf(project.Frames, index);
            tiles.Add(new SheetTile(project.Frames[index].Path, $"#{index}  {Clock(start)}"));
            text.Append(CultureInfo.InvariantCulture, $"\n#{index}: {start} ms, {project.Frames[index].Delay} ms");
        }

        byte[] png;

        try
        {
            png = ContactSheet.Render(tiles, columns, tileWidth);
        }
        catch (InvalidOperationException ex)
        {
            throw new McpException(ex.Message, ex);
        }

        return
        [
            new TextContentBlock { Text = text.ToString() },
            ImageContentBlock.FromBytes(png, "image/png")
        ];
    }

    /// <summary>
    /// Saves a copy of the recording with <paramref name="draw"/> applied to the frames shown in the range. Frames cut by
    /// the range are split first, so the overlay starts and ends exactly there.
    /// </summary>
    private async Task<RecordingInfo> DrawAsync(string? recordingId, int startMs, int? endMs, Action<DrawingContext, int, int> draw, string tool, string kind, string label)
    {
        var project = session.Get(recordingId);
        var end = EndOf(project, startMs, endMs);
        var (frames, first, count) = Timeline.Isolate(project.Frames, startMs, end);
        var description = $"{char.ToUpperInvariant(kind[0])}{kind[1..]} \"{label}\" from {Clock(startMs)} to {Clock(end)}";
        var edit = Record(tool, description, Timeline.Spans(frames)) with { Marks = [new EditMark(kind, startMs, end, label)] };

        try
        {
            var edited = await session.DeriveAsync(project, frames, edit, p => Overlay.Apply(p.Frames.Skip(first).Take(count).Select(s => s.Path), draw));
            return RecorderTools.Describe(edited, session);
        }
        catch (InvalidOperationException ex)
        {
            throw new McpException(ex.Message, ex);
        }
    }

    /// <summary>
    /// The edit record of one step, measured against its direct source; DeriveAsync sets the ids and joins it to the chain.
    /// </summary>
    private static EditRecord Record(string tool, string description, IReadOnlyList<SourceSpan> sources) => new("", "", tool, [description], sources, [], DateTime.Now);

    private static int EndOf(Recording project, int startMs, int? endMs)
    {
        var duration = Timeline.Duration(project.Frames);
        var end = endMs ?? duration;

        if (startMs < 0 || end > duration || startMs >= end)
            throw new McpException($"The range {startMs} to {end} ms must lie inside 0 to {duration} ms and must not be empty.");

        return end;
    }

    private static T ParseEnum<T>(string value, string name) where T : struct, Enum =>
        Enum.TryParse<T>(value, true, out var result) && Enum.IsDefined(result) ? result : throw new McpException($"{name} must be one of: {string.Join(", ", Enum.GetNames<T>().Select(s => s.ToLowerInvariant()))}.");

    private static Color ParseColor(string value, string name)
    {
        try
        {
            if (ColorConverter.ConvertFromString(value) is Color color)
                return color;
        }
        catch (FormatException)
        {
        }

        throw new McpException($"{name} '{value}' is not a color. Use #RRGGBB, #AARRGGBB or a name like white.");
    }

    private static string Clock(int ms) => TimeSpan.FromMilliseconds(ms).ToString(ms >= 3_600_000 ? @"h\:mm\:ss\.f" : @"m\:ss\.f", CultureInfo.InvariantCulture);
}

public sealed record ShortenedPause(int AtMs, int FromMs, int ToMs);

public sealed record OptimizeInfo(RecordingInfo Recording, int SourceDurationMs, int SourceFrames, int FoldedFrames, IReadOnlyList<ShortenedPause> ShortenedPauses);
