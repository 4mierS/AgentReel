using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using Glasstake.Core;
using Glasstake.Direct;

namespace Glasstake.Editing.Shots;

/// <summary>
/// One caption the agent wants to change.
/// </summary>
/// <param name="EditId">The anchored caption in edits.json it rewords (the first caption on the step); null when the
/// step's caption is only in the shot list.</param>
/// <param name="Before">The caption today (null: the step has none).</param>
public sealed record ProposedCaption(string StepId, string? EditId, string? Before, string After)
{
    public string Describe() => Before == null
        ? $"Caption on step \"{StepId}\": new \"{After}\""
        : $"Caption on step \"{StepId}\": \"{Before}\" → \"{After}\"";
}

public enum ProposalState
{
    /// <summary>Waiting for the user's review; nothing was changed.</summary>
    Pending,

    /// <summary>The user kept the review edit: the captions are in edits.json and the shot list.</summary>
    Applied,

    /// <summary>The user rejected it or asked for something else: nothing was changed.</summary>
    Rejected
}

/// <summary>
/// New captions for steps of a filmed shot list, proposed by the agent (for example after a re-shoot found a renamed
/// element: "Enter the customer" on a box now called "Client"). Review before apply: the proposal is saved next to an
/// edit of the take that shows the new captions, the user reviews that edit in Studio, and only a kept review changes
/// edits.json and the shot list. Saved as <see cref="FileName"/> in the review edit's folder.
/// </summary>
/// <param name="TakeId">The raw take the review edit was made from.</param>
public sealed record CaptionProposal(string ShotList, string TakeId, IReadOnlyList<ProposedCaption> Changes, DateTime Created, ProposalState State = ProposalState.Pending, DateTime? Decided = null)
{
    public const string FileName = "CaptionProposal.json";

    /// <summary>
    /// The changes for <paramref name="captions"/> (step id → new caption). Captions that would not change are left out.
    /// </summary>
    /// <exception cref="ArgumentException">An unknown step, an empty caption, or nothing to change.</exception>
    public static CaptionProposal Build(ShotList list, ShotEdits edits, IReadOnlyDictionary<string, string> captions, string takeId)
    {
        if (captions.Count == 0)
            throw new ArgumentException("captions is empty: give step id → new caption.");

        var changes = new List<ProposedCaption>();

        //In shot list order, so the review reads like the video.
        foreach (var step in list.Steps)
        {
            if (captions.FirstOrDefault(f => string.Equals(f.Key, step.Id, StringComparison.Ordinal)) is not { Key: not null } pair)
                continue;

            var after = pair.Value?.Trim();

            if (string.IsNullOrEmpty(after))
                throw new ArgumentException($"The new caption of step \"{step.Id}\" is empty.");

            var anchored = CaptionEdit(edits, step.Id);
            var before = anchored?.Text ?? step.Caption;

            if (string.Equals(before?.Trim(), after, StringComparison.Ordinal))
                continue;

            changes.Add(new ProposedCaption(step.Id, anchored?.Id, before, after));
        }

        var unknown = captions.Keys.Where(w => !list.Steps.Any(a => string.Equals(a.Id, w, StringComparison.Ordinal))).ToList();

        if (unknown.Count > 0)
            throw new ArgumentException($"\"{list.Name}\" has no step {string.Join(", ", unknown.Select(s => $"\"{s}\""))}. Step ids: {string.Join(", ", list.Steps.Select(s => s.Id))}.");

        if (changes.Count == 0)
            throw new ArgumentException("Every proposed caption is the same as today's: nothing to review.");

        return new CaptionProposal(list.Name, takeId, changes, DateTime.Now);
    }

    /// <summary>
    /// The anchored caption a change rewords: the earliest caption on the step (the one guides and reviews show).
    /// </summary>
    public static AnchoredEdit? CaptionEdit(ShotEdits edits, string stepId) =>
        edits.Edits.Where(w => w.Kind == AnchorKind.Caption && string.Equals(w.At.StepId, stepId, StringComparison.Ordinal))
            .OrderBy(o => o.At.OffsetMs)
            .FirstOrDefault();

    /// <summary>
    /// The anchored edits with the new captions (for the review edit, and to save once the user kept it).
    /// </summary>
    public ShotEdits ApplyTo(ShotEdits edits) => new(edits.Edits.Select(edit =>
        Changes.FirstOrDefault(f => f.EditId != null && string.Equals(f.EditId, edit.Id, StringComparison.Ordinal)) is { } change ? edit with { Text = change.After } : edit).ToList());

    /// <summary>
    /// The shot list with the new captions on the steps whose caption is only in the list or still reads as before
    /// (so a later add_step_captions does not bring the old text back).
    /// </summary>
    public ShotList ApplyTo(ShotList list) => list.WithSteps(list.Steps.Select(step =>
        Changes.FirstOrDefault(f => string.Equals(f.StepId, step.Id, StringComparison.Ordinal)) is { } change && (change.EditId == null || string.Equals(step.Caption?.Trim(), change.Before?.Trim(), StringComparison.Ordinal))
            ? step with { Caption = change.After }
            : step).ToList());

    /// <summary>
    /// The review summary: the agent's words, then one line per change.
    /// </summary>
    public string Summary(string? why)
    {
        var text = new StringBuilder();
        text.Append(string.IsNullOrWhiteSpace(why)
            ? string.Create(CultureInfo.InvariantCulture, $"New {(Changes.Count == 1 ? "caption" : $"{Changes.Count} captions")} for \"{ShotList}\".")
            : why.Trim());

        foreach (var change in Changes)
            text.Append('\n').Append(change.Describe());

        return text.ToString();
    }

    public static CaptionProposal? Load(string folder)
    {
        var path = Path.Combine(folder, FileName);

        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<CaptionProposal>(File.ReadAllText(path), Direct.ShotList.Json) : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public void Save(string folder)
    {
        var path = Path.Combine(folder, FileName);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this, Direct.ShotList.Json));
        File.Move(temp, path, true);
    }

    /// <summary>
    /// Renders the take with <paramref name="edits"/> placed (what the next re-shoot would make, with the proposed
    /// captions) as an edit of the take (Edit.json tool "propose_captions"). The take stays unchanged.
    /// </summary>
    public static Recording Render(Recording take, ShotTake shots, ShotEdits edits)
    {
        var resolution = Anchors.Resolve(edits.Edits, shots, take.Duration, take.Width, take.Height);
        var state = Anchors.ToState(resolution.Placed);
        var clips = (IReadOnlyList<Clip>)Clips.FromFrames(take.Frames);

        foreach (var operation in state.Operations)
            clips = operation.Apply(clips, new FramePixels(), CancellationToken.None);

        var plan = EditDocument.Plan(clips, state, take.Width, take.Height, Style.StyleLocation.OverlaysOf(take));
        var record = plan.Record with { Tool = "propose_captions" };

        return RecordingLibrary.Derive(take, plan.Frames, record, project =>
        {
            foreach (var (first, count, draw) in plan.Draws)
                Overlay.Apply(project.Frames.Skip(first).Take(count).Select(s => s.Path), draw);
        });
    }
}
