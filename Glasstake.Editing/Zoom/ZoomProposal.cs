using System.IO;
using System.Text;
using System.Text.Json;
using Glasstake.Core;
using Glasstake.Direct;
using Glasstake.Editing.Shots;

namespace Glasstake.Editing.Zoom;

/// <summary>
/// Zooms the agent wants to add or remove, review before apply: the proposal is saved next to an edit of the recording
/// with every zoom (old and proposed) painted in, the user reviews that edit in Studio, and only a kept review changes
/// edits.json (anchored zooms) or zooms.json (manual zooms). Saved as <see cref="FileName"/> in the review edit's
/// folder; that file also tells the export not to zoom the review edit a second time.
/// </summary>
/// <param name="ShotList">The shot list whose edits.json gets <paramref name="Add"/>, null for a hand recording.</param>
/// <param name="OriginalId">The original recording (its zooms.json gets <paramref name="AddManual"/>).</param>
/// <param name="Add">Zooms anchored to steps.</param>
/// <param name="AddManual">Zooms at fixed times, for hand recordings.</param>
/// <param name="Remove">Ids of zooms to remove (anchored or manual).</param>
public sealed record ZoomProposal(
    string? ShotList,
    string OriginalId,
    IReadOnlyList<AnchoredEdit> Add,
    IReadOnlyList<ManualZoom> AddManual,
    IReadOnlyList<string> Remove,
    ProposalState State = ProposalState.Pending,
    DateTime? Decided = null)
{
    public const string FileName = "ZoomProposal.json";

    public bool IsEmpty => Add.Count == 0 && AddManual.Count == 0 && Remove.Count == 0;

    /// <summary>
    /// One line per change, for the review and the agent.
    /// </summary>
    public IReadOnlyList<string> Changes(ZoomSource source)
    {
        var lines = new List<string>();
        lines.AddRange(Add.Select(s => "Add " + Lower(s.Describe())));
        lines.AddRange(AddManual.Select(s => "Add " + Lower(s.Describe())));

        var anchored = source.ShotListFolder == null ? [] : ShotEdits.Load(source.ShotListFolder).Edits;
        var manual = ManualZooms.Load(source.ManualFolder).Zooms;

        foreach (var id in Remove)
        {
            var text = anchored.FirstOrDefault(f => f.Id == id)?.Describe() ?? manual.FirstOrDefault(f => f.Id == id)?.Describe() ?? $"zoom {id}";
            lines.Add("Remove " + Lower(text));
        }

        return lines;
    }

    /// <summary>
    /// The review summary: the agent's words, then one line per change.
    /// </summary>
    public string Summary(string? why, ZoomSource source)
    {
        var changes = Changes(source);
        var text = new StringBuilder(string.IsNullOrWhiteSpace(why) ? (changes.Count == 1 ? changes[0] + "." : $"{changes.Count} zoom changes.") : why.Trim());

        foreach (var line in changes)
            text.Append('\n').Append(line);

        return text.ToString();
    }

    /// <summary>
    /// The anchored edits with this proposal applied (all kinds, so edits.json keeps its captions and cuts).
    /// </summary>
    public ShotEdits ApplyTo(ShotEdits edits) => new([.. edits.Edits.Where(w => !Remove.Contains(w.Id)), .. Add]);

    public ManualZooms ApplyTo(ManualZooms zooms) => new([.. zooms.Zooms.Where(w => !Remove.Contains(w.Id)), .. AddManual]);

    /// <summary>
    /// Checks that every removed id exists and every added zoom has a target. Throws <see cref="ArgumentException"/>.
    /// </summary>
    public void Validate(ZoomSource source)
    {
        if (IsEmpty)
            throw new ArgumentException("The proposal changes nothing.");

        if (Add.Count > 0 && source.ShotListFolder == null)
            throw new ArgumentException($"'{source.Original.Id}' was not filmed from a shot list: give startMs/endMs and an area instead of steps.");

        foreach (var edit in Add)
        {
            if (edit.Kind != AnchorKind.Zoom)
                throw new ArgumentException("Only zooms can be proposed here.");

            if (!edit.FollowElement && edit.Area is not { Width: > 0, Height: > 0 })
                throw new ArgumentException("A zoom needs the step's element (followElement) or an area.");
        }

        var known = (source.ShotListFolder == null ? [] : ShotEdits.Load(source.ShotListFolder).Edits.Where(w => w.Kind == AnchorKind.Zoom).Select(s => s.Id))
            .Concat(ManualZooms.Load(source.ManualFolder).Zooms.Select(s => s.Id)).ToHashSet(StringComparer.Ordinal);

        if (Remove.FirstOrDefault(f => !known.Contains(f)) is { } unknown)
            throw new ArgumentException($"There is no zoom '{unknown}'. list_zooms shows the ids.");
    }

    /// <summary>
    /// Renders <paramref name="project"/> with its zooms after this proposal, painted into the frames (Edit.json tool
    /// "add_zoom"), and saves the proposal in it. Frames are split while a zoom moves (30 per second), so the review
    /// shows the ease. Nothing else changes.
    /// </summary>
    public Recording Render(Recording project, ZoomSource source, string description, ShotListStore? store = null)
    {
        var anchored = source.ShotListFolder == null ? null : ApplyTo(ShotEdits.Load(source.ShotListFolder)).Edits;
        var manual = ApplyTo(ManualZooms.Load(source.ManualFolder));
        var track = ZoomPlan.For(project, anchored, manual, store);
        var split = track.Split(project.Frames.Select(s => s.Delay).ToList(), ZoomStage.StepFor(30));
        var frames = split.Select(s => Timeline.CopyOf(project.Frames[s.Index], s.DelayMs)).ToList();
        var record = new EditRecord("", "", "add_zoom", [description], Timeline.Spans(frames), [], DateTime.Now);

        var review = RecordingLibrary.Derive(project, frames, record, recording =>
        {
            for (var i = 0; i < split.Count; i++)
                if (split[i].View is { } view)
                    ZoomStage.PaintFile(recording.Frames[i].Path, view);
        });

        Save(review.Folder);
        return review;
    }

    /// <summary>
    /// Writes the proposal into edits.json and zooms.json.
    /// </summary>
    public void Apply(ZoomSource source)
    {
        if (source.ShotListFolder != null && (Add.Count > 0 || Remove.Count > 0))
        {
            var edits = ShotEdits.Load(source.ShotListFolder);
            var next = ApplyTo(edits);

            if (next.Edits.Count != edits.Edits.Count || Add.Count > 0)
                next.Save(source.ShotListFolder);
        }

        if (AddManual.Count > 0 || Remove.Count > 0)
        {
            var zooms = ManualZooms.Load(source.ManualFolder);
            var next = ApplyTo(zooms);

            if (next.Zooms.Count != zooms.Zooms.Count || AddManual.Count > 0)
                next.Save(source.ManualFolder);
        }
    }

    public static ZoomProposal? Load(string folder)
    {
        var path = Path.Combine(folder, FileName);

        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<ZoomProposal>(File.ReadAllText(path), Direct.ShotList.Json) : null;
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

    private static string Lower(string text) => text.Length == 0 ? text : char.ToLowerInvariant(text[0]) + text[1..];
}
