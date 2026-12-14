using System.Globalization;
using System.Text;
using Glasstake.Direct;
using Glasstake.Editing.Shots;

namespace Glasstake.Editing.Guides;

/// <summary>
/// How a step's caption and its plain-words action text share the guide.
/// </summary>
public enum GuideCaptions
{
    /// <summary>The caption is the step's heading, the action text ("Click the “Export…” button") follows it.</summary>
    Complement,

    /// <summary>Only the caption is shown; steps without a caption show the action text.</summary>
    Replace
}

/// <summary>
/// Which moment of a step the screenshot shows.
/// </summary>
public enum GuideShot
{
    /// <summary>Just before the action: the element to click is still visible (clicks).</summary>
    Before,

    /// <summary>After the action and its settle pause: the typed text, the picked item, the opened app.</summary>
    After
}

/// <param name="Culture">Language of the action texts; null is English.</param>
/// <param name="Captions">How captions and action texts share a step.</param>
/// <param name="Highlight">Draw a box around the step's element on its screenshot.</param>
/// <param name="Padding">Pixels between the element and the highlight box.</param>
/// <param name="Title">The guide's title; default: the goal of the shot list's draft, else its description, else its name.</param>
/// <param name="CropDialogs">Crop the screenshot of a step inside a dialog to the dialog, so a change in the main window
/// behind it does not change the dialog's screenshot.</param>
/// <param name="DialogMargin">Pixels of plain background around a cropped dialog.</param>
/// <param name="AllowFailed">Write the guide of a take whose steps failed (<see cref="ShotTake.Failed"/>). Off: export
/// refuses it with <see cref="FailedTakeException"/>. On: the guide starts with a visible warning that lists the failed
/// steps, and publish refuses it unless forced too.</param>
public sealed record GuideOptions(
    CultureInfo? Culture = null,
    GuideCaptions Captions = GuideCaptions.Complement,
    bool Highlight = true,
    int Padding = 6,
    string? Title = null,
    bool CropDialogs = true,
    int DialogMargin = 12,
    bool AllowFailed = false);

/// <summary>
/// One step of a guide.
/// </summary>
/// <param name="Number">1-based number in the guide (steps that are left out do not count).</param>
/// <param name="Heading">The caption, or the action text when there is no caption.</param>
/// <param name="Body">The action text below a caption, null when the heading already says it.</param>
/// <param name="AltText">The screenshot's alternative text (the action text).</param>
/// <param name="Image">The screenshot's path relative to guide.md (forward slashes), null when the step has none.</param>
/// <param name="TakeMs">The moment of the take the screenshot shows, null when the step did not play.</param>
/// <param name="Shot">Before or after the step's action.</param>
/// <param name="Element">The step's element in take pixels, for the highlight; null for none.</param>
/// <param name="Note">Why the step has no screenshot (written as a Markdown comment, invisible on the page).</param>
/// <param name="Dialog">The dialog the screenshot is cropped to, in take pixels; null for the whole take area.</param>
public sealed record GuideStep(int Number, string StepId, ShotAction Action, string Heading, string? Body, string AltText, string? Image, int? TakeMs, GuideShot Shot, Box? Element, string? Note = null, Box? Dialog = null);

/// <param name="ShotList">The shot list's name, written into the header comment.</param>
/// <param name="Failure">The take's steps that did not play; null for a good take. Such a guide starts with a warning
/// and carries <see cref="Guide.FailedTakeMarker"/>.</param>
public sealed record GuideDocument(string ShotList, string Title, string? Intro, IReadOnlyList<GuideStep> Steps, GuideFailure? Failure = null);

/// <summary>
/// The steps that did not play in the take a guide was made from.
/// </summary>
/// <param name="StepIds">Their ids, in shot list order.</param>
/// <param name="Lines">One line each, with the reason (<see cref="ShotTake.DescribeFailures"/>).</param>
public sealed record GuideFailure(IReadOnlyList<string> StepIds, IReadOnlyList<string> Lines);

/// <summary>
/// A how-to in Markdown, made from a shot list and a filmed take: one section per step with its caption, the step in
/// plain words and a screenshot from the take. Everything here is pure (no files, no pixels): the same shot list, take
/// and edits always give the same text, so a re-shoot only changes the guide where the app or the captions changed.
/// </summary>
public static class Guide
{
    public const string FileName = "guide.md";
    public const string ImagesFolder = "images";

    /// <summary>
    /// The start of the comment line in guide.md that marks the guide of a failed take (written only when forced). The
    /// failed step ids follow it, comma-separated. Publish looks for it (Glasstake.Publish's PublishPlanner.FailedTakeMarker
    /// is the same text).
    /// </summary>
    public const string FailedTakeMarker = "<!-- Glasstake: failed take; steps that did not play: ";

    /// <summary>
    /// The steps of the guide. Steps that only wait or pause (and close the app) are left out unless they have a caption.
    /// </summary>
    /// <param name="draftGoal">The goal of the shot list's draft (director mode), a title candidate.</param>
    public static GuideDocument Plan(ShotList list, ShotTake take, ShotEdits edits, GuideOptions? options = null, string? draftGoal = null)
    {
        options ??= new GuideOptions();

        var included = new List<(ShotStep Step, string? Caption)>();

        foreach (var step in list.Steps)
        {
            var caption = CaptionOf(step, take, edits);

            if (caption == null && step.Action is ShotAction.Pause or ShotAction.WaitFor or ShotAction.Close)
                continue;

            included.Add((step, caption));
        }

        var digits = Math.Max(2, included.Count.ToString(CultureInfo.InvariantCulture).Length);
        var steps = new List<GuideStep>();

        foreach (var (step, caption) in included)
        {
            var number = steps.Count + 1;
            var action = StepText.Describe(step, options.Culture);
            var heading = caption ?? action;
            var body = caption != null && options.Captions == GuideCaptions.Complement && !string.Equals(caption, action, StringComparison.Ordinal) ? action : null;
            var shot = ShotOf(step.Action);
            var played = take.Find(step.Id);

            if (step.Action == ShotAction.Close)
            {
                //The take ends before the app closes: nothing to show.
                steps.Add(new GuideStep(number, step.Id, step.Action, heading, body, action, null, null, shot, null));
                continue;
            }

            if (played is not { Played: true })
            {
                var why = played == null ? "the step is not in this take" : $"the step did not play in this take ({played.Status.ToString().ToLowerInvariant()})";
                steps.Add(new GuideStep(number, step.Id, step.Action, heading, body, action, null, null, shot, null, "no screenshot: " + why));
                continue;
            }

            var element = options.Highlight && step.Action is not (ShotAction.Launch or ShotAction.Pause) && played.Element is { IsEmpty: false } box ? box : (Box?)null;
            var image = $"{ImagesFolder}/{number.ToString(CultureInfo.InvariantCulture).PadLeft(digits, '0')}-{FileSafe(step.Id)}.png";

            var dialog = options.CropDialogs && played.Dialog is { IsEmpty: false } frame ? frame : (Box?)null;
            steps.Add(new GuideStep(number, step.Id, step.Action, heading, body, action, image, MomentOf(played, shot), shot, element, null, dialog));
        }

        var title = FirstText(options.Title, draftGoal, list.Description, list.Name)!;
        var intro = FirstText(list.Description) is { } description && !string.Equals(description, title, StringComparison.Ordinal) ? description : null;

        var failure = take.Failed ? new GuideFailure(take.FailedSteps.Select(s => s.StepId).ToList(), take.DescribeFailures()) : null;
        return new GuideDocument(list.Name, title, intro, steps, failure);
    }

    /// <summary>
    /// The caption of a step: an anchored caption from edits.json (the earliest on the step), else the shot list's, else
    /// the one the take was filmed with.
    /// </summary>
    public static string? CaptionOf(ShotStep step, ShotTake take, ShotEdits edits) =>
        FirstText(
            edits.Edits.Where(w => w.Kind == AnchorKind.Caption && string.Equals(w.At.StepId, step.Id, StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(w.Text))
                .OrderBy(o => o.At.OffsetMs)
                .Select(s => s.Text)
                .FirstOrDefault(),
            step.Caption,
            take.Find(step.Id)?.Caption);

    /// <summary>
    /// Clicks show the element before it is clicked; everything else shows the result of the step.
    /// </summary>
    public static GuideShot ShotOf(ShotAction action) => action is ShotAction.Click or ShotAction.DoubleClick or ShotAction.Close ? GuideShot.Before : GuideShot.After;

    /// <summary>
    /// The take time the screenshot shows: the step's start (the frame before the action), or the last moment of the step.
    /// </summary>
    public static int MomentOf(TakeStep step, GuideShot shot) => shot == GuideShot.Before ? step.StartMs : Math.Max(step.StartMs, step.EndMs - 1);

    /// <summary>
    /// The guide as Markdown, "\n" line ends, no dates or recording ids, so two exports of the same take are identical.
    /// </summary>
    public static string ToMarkdown(GuideDocument guide)
    {
        var text = new StringBuilder();

        text.Append("<!-- Made by Glasstake from the shot list \"").Append(Comment(guide.ShotList)).Append("\". It is made again on every re-shoot: change the shot list or its captions, not this file. -->\n\n");
        //Forced (allowFailed): visible on the page, and marked for publish, which refuses it unless forced again.
        if (guide.Failure != null)
            text.Append(FailedTakeMarker).Append(Comment(string.Join(", ", guide.Failure.StepIds))).Append(" -->\n\n");

        text.Append("# ").Append(Escape(guide.Title)).Append("\n\n");

        if (guide.Failure != null)
        {
            text.Append("> **Warning: this guide is incomplete.** It was made from a take in which these steps did not play, so it does not show what the shot list describes:\n>\n");

            foreach (var line in guide.Failure.Lines)
                text.Append("> - ").Append(Escape(line)).Append('\n');

            text.Append(">\n> Fix the shot list and film it again before publishing this guide.\n\n");
        }

        if (guide.Intro != null)
            text.Append(Escape(guide.Intro)).Append("\n\n");

        foreach (var step in guide.Steps)
        {
            text.Append("## ").Append(step.Number.ToString(CultureInfo.InvariantCulture)).Append(". ").Append(Escape(step.Heading)).Append("\n\n");

            if (step.Body != null)
                text.Append(Escape(step.Body)).Append("\n\n");

            if (step.Image != null)
                text.Append("![").Append(AltText(step.AltText)).Append("](").Append(step.Image).Append(")\n\n");
            else if (step.Note != null)
                text.Append("<!-- ").Append(Comment(step.Note)).Append(" -->\n\n");
        }

        //One newline at the end, like most editors save Markdown.
        return text.ToString().TrimEnd('\n') + "\n";
    }

    /// <summary>
    /// A step id as part of a file name: letters, digits, '-' and '_' stay, everything else becomes '-'.
    /// </summary>
    public static string FileSafe(string id)
    {
        var safe = new string(id.Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? char.ToLowerInvariant(c) : '-').ToArray()).Trim('-');
        return safe.Length == 0 ? "step" : safe;
    }

    /// <summary>
    /// Text that Markdown shows as written: characters that start emphasis, links, HTML or code are escaped, and so are
    /// characters that would make a line a heading, list or quote.
    /// </summary>
    public static string Escape(string text)
    {
        var line = string.Join(" ", text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        var result = new StringBuilder(line.Length + 8);

        foreach (var c in line)
        {
            if (c is '\\' or '`' or '*' or '_' or '[' or ']' or '<' or '>' or '|')
                result.Append('\\');

            result.Append(c);
        }

        //A line that starts like a heading, list or quote.
        if (result.Length > 0 && result[0] is '#' or '+' or '-' or '=')
            result.Insert(0, '\\');

        var digits = 0;

        while (digits < result.Length && char.IsAsciiDigit(result[digits]))
            digits++;

        if (digits > 0 && digits < result.Length && result[digits] is '.' or ')')
            result.Insert(digits, '\\');

        return result.ToString();
    }

    private static string AltText(string text) => Escape(text).Replace("\\[", "", StringComparison.Ordinal).Replace("\\]", "", StringComparison.Ordinal);

    private static string Comment(string text) => text.Replace("--", "- -", StringComparison.Ordinal).Replace('\n', ' ').Replace('\r', ' ');

    private static string? FirstText(params string?[] candidates) => candidates.FirstOrDefault(f => !string.IsNullOrWhiteSpace(f))?.Trim();
}
