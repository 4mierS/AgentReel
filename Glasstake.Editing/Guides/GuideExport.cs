using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Glasstake.Core;
using Glasstake.Direct;
using Glasstake.Editing.Privacy;
using Glasstake.Editing.Shots;
using PrivacyBox = Glasstake.Editing.Privacy.Box;

namespace Glasstake.Editing.Guides;

/// <summary>
/// What a guide is made from: a shot list, a take of it, the frames of that take or of a version of it, and the shot
/// list's anchored edits (for captions).
/// </summary>
/// <param name="Frames">The frames of the recording the screenshots come from: the raw take, or a version of it (cuts,
/// redactions) when <paramref name="Sources"/> is given.</param>
/// <param name="Sources">For a version: the take time range each frame shows (Edit.json); null for the take itself.</param>
/// <param name="DraftGoal">The goal of the shot list's draft, a title candidate.</param>
public sealed record GuideSource(ShotList List, ShotTake Take, IReadOnlyList<RecordedFrame> Frames, IReadOnlyList<SourceSpan>? Sources, ShotEdits Edits, string? DraftGoal = null);

/// <summary>
/// How the screenshots are checked for private data before the guide is written.
/// </summary>
/// <param name="Scan">Scan the screenshots (Windows OCR on this machine, like scan_privacy). Off: the result warns that
/// the guide was not checked.</param>
/// <param name="Redact">Cover medium and high findings with a solid box. Off: the result lists them as a warning.</param>
/// <param name="Scanner">The scanner; default <see cref="PrivacyScanner.ScanAsync"/>. Tests pass their own.</param>
public sealed record GuidePrivacy(bool Scan = true, bool Redact = true, Func<IReadOnlyList<RecordedFrame>, CancellationToken, Task<PrivacyScan>>? Scanner = null);

/// <param name="Path">The written guide.md.</param>
/// <param name="Images">The screenshot files, relative to the guide's folder.</param>
/// <param name="Changed">Files that were written because they are new or differ (unchanged files are not touched).</param>
/// <param name="Removed">Screenshots of an earlier export that the guide no longer uses, deleted.</param>
/// <param name="Redacted">Findings covered in the screenshots.</param>
/// <param name="Open">Findings still visible (low ones, or all when redaction was off).</param>
/// <param name="PrivacyWarning">Set when the screenshots were not scanned, or a scan found data that is still visible.</param>
public sealed record GuideResult(string Path, GuideDocument Guide, IReadOnlyList<string> Images, IReadOnlyList<string> Changed, IReadOnlyList<string> Removed,
    IReadOnlyList<GuideFinding> Redacted, IReadOnlyList<GuideFinding> Open, string? PrivacyWarning);

/// <summary>
/// A private finding in a guide screenshot. Holds the masked value only.
/// </summary>
public sealed record GuideFinding(string StepId, string Image, PrivacyKind Kind, PrivacySeverity Severity, string Masked, PrivacyBox Box);

/// <summary>
/// Writes a guide: <c>&lt;folder&gt;/guide.md</c> and <c>&lt;folder&gt;/images/&lt;nn&gt;-&lt;step id&gt;.png</c>. The same
/// inputs always give byte-identical files, so a docs repository only sees a change where the app or the captions changed.
/// </summary>
public static class GuideExport
{
    private static readonly Regex OwnImage = new(@"^\d{2,}-[a-z0-9_-]+\.png$", RegexOptions.CultureInvariant);

    public static async Task<GuideResult> ExportAsync(GuideSource source, string folder, GuideOptions? options = null, GuidePrivacy? privacy = null, CancellationToken cancellationToken = default)
    {
        options ??= new GuideOptions();
        privacy ??= new GuidePrivacy();

        if (source.Frames.Count == 0)
            throw new InvalidOperationException("The recording has no frames.");

        //A guide of a broken take shows something else than the shot list says: only when forced, and then it says so.
        if (source.Take.Failed && !options.AllowFailed)
            throw new FailedTakeException(FailedTakeException.Describe("No guide was written", source.Take) +
                                          " Fix the shot list and film it again, or force the guide (--allow-failed / allowFailed): it then starts with a warning.", source.Take);

        var guide = Guide.Plan(source.List, source.Take, source.Edits, options, source.DraftGoal);
        var clock = new TakeClock(source.Take, source.Frames, source.Sources);

        //Steps whose moment was cut from the recording lose their screenshot.
        var shots = new List<(GuideStep Step, GuidePixels Pixels)>();
        var steps = new List<GuideStep>();

        foreach (var step in guide.Steps)
        {
            if (step.Image == null || step.TakeMs is not { } takeMs)
            {
                steps.Add(step);
                continue;
            }

            if (clock.FromTake(takeMs, takeMs + 1) is not { } range)
            {
                steps.Add(step with { Image = null, Note = "no screenshot: the step was cut from this recording" });
                continue;
            }

            var pixels = GuidePixels.Load(FrameAt(source.Frames, range.StartMs).Path);
            var shot = step;

            if (step.Dialog is { } dialog && CropArea(dialog, pixels.Width, pixels.Height) is { } area)
            {
                pixels = pixels.Crop(area.X, area.Y, area.Width, area.Height, options.DialogMargin, DialogBackground);
                shot = step with { Element = step.Element is { } e ? new Glasstake.Direct.Box(e.X - area.X + options.DialogMargin, e.Y - area.Y + options.DialogMargin, e.Width, e.Height) : null };
            }

            shots.Add((shot, pixels));
            steps.Add(step);
        }

        guide = guide with { Steps = steps };
        cancellationToken.ThrowIfCancellationRequested();

        var (redacted, open, warning) = await CheckPrivacyAsync(shots, privacy, cancellationToken);

        foreach (var (step, pixels) in shots)
        {
            if (step.Element is { } element)
                Highlight(pixels, element, options.Padding);
        }

        //Written last, so a failed scan leaves the guide of the last export as it was.
        Directory.CreateDirectory(Path.Combine(folder, Guide.ImagesFolder));

        var changed = new List<string>();
        var images = new List<string>();

        foreach (var (step, pixels) in shots)
        {
            images.Add(step.Image!);

            if (GuidePng.Write(Path.Combine(folder, step.Image!), GuidePng.Encode(pixels)))
                changed.Add(step.Image!);
        }

        var removed = RemoveStale(folder, images);
        var path = Path.Combine(folder, Guide.FileName);

        if (Write(path, Guide.ToMarkdown(guide)))
            changed.Add(Guide.FileName);

        return new GuideResult(path, guide, images, changed, removed, redacted, open, warning);
    }

    /// <summary>
    /// Around a cropped dialog: a light neutral gray, like a Windows 11 background.
    /// </summary>
    public static readonly System.Windows.Media.Color DialogBackground = System.Windows.Media.Color.FromRgb(0xF3, 0xF3, 0xF3);

    /// <summary>
    /// The part of the frame a dialog screenshot shows: the dialog clipped to the frame. Null when nothing of it is in
    /// the frame, or when it covers nearly all of it (then it is the main window under another title, not a dialog).
    /// </summary>
    public static Glasstake.Direct.Box? CropArea(Glasstake.Direct.Box dialog, int width, int height)
    {
        var left = Math.Clamp(dialog.X, 0, width);
        var top = Math.Clamp(dialog.Y, 0, height);
        var right = Math.Clamp(dialog.X + dialog.Width, left, width);
        var bottom = Math.Clamp(dialog.Y + dialog.Height, top, height);
        var area = (long)(right - left) * (bottom - top);

        return area <= 0 || area >= 0.9 * width * height ? null : new Glasstake.Direct.Box(left, top, right - left, bottom - top);
    }

    /// <summary>
    /// The frame shown at <paramref name="ms"/>; past the end, the last frame.
    /// </summary>
    public static RecordedFrame FrameAt(IReadOnlyList<RecordedFrame> frames, int ms)
    {
        var elapsed = 0;

        foreach (var frame in frames)
        {
            if (ms < elapsed + frame.Delay)
                return frame;

            elapsed += frame.Delay;
        }

        return frames[^1];
    }

    private static async Task<(List<GuideFinding> Redacted, List<GuideFinding> Open, string? Warning)> CheckPrivacyAsync(List<(GuideStep Step, GuidePixels Pixels)> shots, GuidePrivacy privacy, CancellationToken cancellationToken)
    {
        if (shots.Count == 0)
            return ([], [], null);

        if (!privacy.Scan)
            return ([], [], "The screenshots were not scanned for private data. If they show real data, export again with the privacy scan on, or check every picture before publishing.");

        //The scanner reads files: the plain screenshots (no highlight) go to a temporary folder.
        var temp = Path.Combine(Path.GetTempPath(), "Glasstake.Guide-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(temp);

        PrivacyScan scan;

        try
        {
            var frames = shots.Select((s, i) =>
            {
                var path = Path.Combine(temp, i.ToString("D3", CultureInfo.InvariantCulture) + ".png");
                File.WriteAllBytes(path, GuidePng.Encode(s.Pixels));
                return new RecordedFrame(path, 1000) { Index = i };
            }).ToList();

            scan = await (privacy.Scanner ?? ((f, t) => PrivacyScanner.ScanAsync(f, cancellationToken: t)))(frames, cancellationToken);
        }
        catch (InvalidOperationException ex)
        {
            //No OCR language installed, for example. A warning, not a failure, like export.
            return ([], [], "The screenshots could not be scanned for private data (" + ex.Message + "). Check every picture before publishing.");
        }
        finally
        {
            try
            {
                Directory.Delete(temp, true);
            }
            catch (IOException)
            {
                //A scanner may still hold a file; the temp folder is cleaned up by the system.
            }
        }

        var redacted = new List<GuideFinding>();
        var open = new List<GuideFinding>();

        foreach (var finding in scan.Findings)
        {
            var remove = privacy.Redact && finding.Severity >= PrivacySeverity.Medium;

            foreach (var region in finding.Regions.Where(w => w.Frame >= 0 && w.Frame < shots.Count).OrderBy(o => o.Frame))
            {
                var (step, pixels) = shots[region.Frame];
                var item = new GuideFinding(step.StepId, step.Image!, finding.Kind, finding.Severity, finding.Masked, region.Box);

                if (remove)
                {
                    Redactor.Redact(pixels.Pixels, pixels.Width, pixels.Height, [region.Box], RedactionStyle.Box);
                    redacted.Add(item);
                }
                else
                {
                    open.Add(item);
                }
            }
        }

        var visible = open.Where(w => w.Severity >= PrivacySeverity.Medium).ToList();
        var warning = visible.Count == 0
            ? null
            : $"{visible.Count} private finding(s) are visible in the screenshots ({string.Join(", ", visible.Take(8).Select(s => $"{RedactionPlan.Name(s.Kind)} {s.Masked} in {s.Image}"))}). Export again with redaction on, or confirm with the user that they may stay.";

        return (redacted, open, warning);
    }

    private static void Highlight(GuidePixels pixels, Glasstake.Direct.Box element, int padding)
    {
        var area = Anchors.ElementArea(element, padding, pixels.Width, pixels.Height);

        if (area.IsEmpty)
            return;

        var thickness = (int)HighlightItem.Thickness(pixels.Height);
        pixels.Outline((int)area.X, (int)area.Y, (int)area.Width, (int)area.Height, thickness, HighlightItem.Color);
    }

    /// <summary>
    /// Deletes screenshots of an earlier export (named like ours) that this guide does not use, so a renamed or removed
    /// step does not leave its picture behind. Other files in the folder are left alone.
    /// </summary>
    private static List<string> RemoveStale(string folder, IReadOnlyCollection<string> keep)
    {
        var removed = new List<string>();
        var images = Path.Combine(folder, Guide.ImagesFolder);
        var kept = keep.Select(s => s[(Guide.ImagesFolder.Length + 1)..]).ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var file in Directory.EnumerateFiles(images, "*.png").Order(StringComparer.Ordinal))
        {
            var name = Path.GetFileName(file);

            if (!OwnImage.IsMatch(name) || kept.Contains(name))
                continue;

            File.Delete(file);
            removed.Add(Guide.ImagesFolder + "/" + name);
        }

        return removed;
    }

    private static bool Write(string path, string text)
    {
        var bytes = new UTF8Encoding(false).GetBytes(text);

        if (File.Exists(path) && File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes))
            return false;

        var temp = path + ".tmp";
        File.WriteAllBytes(temp, bytes);
        File.Move(temp, path, true);
        return true;
    }
}
