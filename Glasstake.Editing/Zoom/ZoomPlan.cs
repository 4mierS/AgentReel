using System.IO;
using System.Text.Json;
using Glasstake.Core;
using Glasstake.Direct;
using Glasstake.Editing.Shots;

namespace Glasstake.Editing.Zoom;

/// <summary>
/// Where the zooms of a recording are kept and which take they are measured on.
/// </summary>
/// <param name="Original">The first recording of the edit chain (the raw take of a shot list); zoom times are in its time.</param>
/// <param name="Take">How <paramref name="Original"/> was filmed, null for a hand recording.</param>
/// <param name="ShotListFolder">The shot list's folder (its edits.json holds the anchored zooms), null for a hand recording.</param>
public sealed record ZoomSource(Recording Original, ShotTake? Take, string? ShotListFolder)
{
    /// <summary>
    /// The folder of zooms.json (manual zooms): the original recording's folder.
    /// </summary>
    public string ManualFolder => Original.Folder;

    public string? ShotList => Take?.ShotList;
}

/// <summary>
/// One zoom of a recording, for lists (MCP list_zooms, Studio's zoom panel).
/// </summary>
/// <param name="Id">The zoom's id in edits.json or zooms.json.</param>
/// <param name="Anchored">True for a zoom anchored to steps (edits.json), false for a manual one (zooms.json).</param>
/// <param name="StartMs">Where it starts in the listed recording, null when it does not play there.</param>
/// <param name="Note">Where it lands, or why it does not ("step \"refresh\" is missing in this build").</param>
/// <param name="EaseMs">How long it moves in and out.</param>
public sealed record ZoomEntry(string Id, bool Anchored, string Description, int? StartMs, int? EndMs, ZoomRect? View, string Note, int EaseMs = ZoomGeometry.DefaultEaseMs);

/// <summary>
/// The zooms of a recording, in its own time: the shot list's anchored zooms (edits.json) placed on the take with its
/// element bounds (so a re-shoot follows a moved button), and the manual zooms of a hand recording (zooms.json),
/// both mapped through the edit chain (cuts, speed changes) to the recording that is exported.
/// </summary>
public static class ZoomPlan
{
    /// <summary>
    /// Where a recording's zooms are kept.
    /// </summary>
    public static ZoomSource Locate(Recording recording, ShotListStore? store = null)
    {
        if (Takes.Of(recording) is { } found)
            return new ZoomSource(found.Original, found.Take, (store ?? new ShotListStore()).FolderOf(found.Take.ShotList));

        if (ReviewFiles.ReadEdit(recording.Folder)?.OriginalId is { Length: > 0 } originalId && Recording.Load(RecordingStore.FolderOf(originalId)) is { } original)
            return new ZoomSource(original, null, null);

        return new ZoomSource(recording, null, null);
    }

    /// <summary>
    /// True for a review edit with its zooms painted in already (add_zoom's review): exporting it must not zoom twice.
    /// </summary>
    public static bool IsBaked(Recording recording) => File.Exists(Path.Combine(recording.Folder, ZoomProposal.FileName));

    /// <summary>
    /// The zoom track of <paramref name="recording"/> as saved (edits.json and zooms.json); null when it has no zoom,
    /// its zooms are painted in already, or its files cannot be read (an export never fails for a zoom).
    /// </summary>
    public static ZoomTrack? For(Recording recording)
    {
        try
        {
            if (IsBaked(recording))
                return null;

            var track = For(recording, null, null);
            return track.IsEmpty ? null : track;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// The zoom track of <paramref name="recording"/> with the given zooms instead of the saved ones (a proposal under
    /// review). Null lists mean "as saved".
    /// </summary>
    public static ZoomTrack For(Recording recording, IEnumerable<AnchoredEdit>? anchored, ManualZooms? manual, ShotListStore? store = null)
    {
        var entries = List(recording, anchored, manual, store);
        var (width, height) = SizeOf(recording);
        var spans = entries.Where(w => w is { StartMs: not null, EndMs: not null, View: not null })
            .Select(s => new ZoomSpan(s.StartMs!.Value, s.EndMs!.Value, s.View!.Value, s.EaseMs, s.Id));

        return new ZoomTrack(spans, width, height);
    }

    /// <summary>
    /// Every zoom of the recording with where it lands in it.
    /// </summary>
    public static List<ZoomEntry> List(Recording recording, IEnumerable<AnchoredEdit>? anchored = null, ManualZooms? manual = null, ShotListStore? store = null)
    {
        var source = Locate(recording, store);
        var (width, height) = SizeOf(source.Original);
        var result = new List<ZoomEntry>();

        if (source.Take != null && source.ShotListFolder != null)
        {
            var zooms = (anchored ?? ShotEdits.Load(source.ShotListFolder).Edits).Where(w => w.Kind == AnchorKind.Zoom).ToList();
            var resolution = Anchors.Resolve(zooms, source.Take, source.Original.Duration, width, height);

            foreach (var placed in resolution.Placed)
            {
                var area = placed.Area ?? System.Windows.Rect.Empty;
                var target = new ZoomRect(area.X, area.Y, area.Width, area.Height);

                //A followed element is padded already (Anchors.Resolve); a fixed area gets its padding here.
                var view = ZoomGeometry.View(target, placed.Edit.FollowElement ? 0 : placed.Edit.Padding, placed.Edit.ZoomLevel, width, height);
                result.Add(Map(recording, source, placed.Edit.Id, true, placed.Edit.Describe(), placed.StartMs, placed.EndMs, view, placed.Note, placed.Edit.EaseMs));
            }

            result.AddRange(resolution.Dropped.Select(s => new ZoomEntry(s.Edit.Id, true, s.Edit.Describe(), null, null, null, s.Reason)));
        }

        foreach (var zoom in (manual ?? ManualZooms.Load(source.ManualFolder)).Zooms)
        {
            var area = new ZoomRect(zoom.Area.X, zoom.Area.Y, zoom.Area.Width, zoom.Area.Height);
            var start = Math.Clamp(zoom.StartMs, 0, source.Original.Duration);
            var end = Math.Clamp(zoom.EndMs, 0, source.Original.Duration);

            if (end <= start || area.IsEmpty || area.X >= width || area.Y >= height || area.Right <= 0 || area.Bottom <= 0)
            {
                result.Add(new ZoomEntry(zoom.Id, false, zoom.Describe(), null, null, null, "it lies outside the recording"));
                continue;
            }

            var view = ZoomGeometry.View(area, zoom.Padding, zoom.Level, width, height);
            result.Add(Map(recording, source, zoom.Id, false, zoom.Describe(), start, end, view, "at its times", zoom.EaseMs));
        }

        return result;
    }

    private static ZoomEntry Map(Recording recording, ZoomSource source, string id, bool anchored, string description, int startMs, int endMs, ZoomRect view, string note, int? easeMs)
    {
        var ease = Math.Clamp(easeMs ?? ZoomGeometry.DefaultEaseMs, 0, ZoomGeometry.MaxEaseMs);
        var range = Takes.InRecording(recording, source.Original, startMs, endMs);

        return range is { } r && r.EndMs > r.StartMs
            ? new ZoomEntry(id, anchored, description, r.StartMs, r.EndMs, view, note, ease)
            : new ZoomEntry(id, anchored, description, null, null, null, $"its part was cut from '{recording.Id}'");
    }

    /// <summary>
    /// The original recording's time shown at <paramref name="ms"/> of <paramref name="recording"/> (an edit of it, or
    /// itself), so a manual zoom set on an edit lands on the same picture in every other edit of the chain.
    /// </summary>
    public static int ToOriginal(Recording recording, ZoomSource source, int ms)
    {
        if (string.Equals(recording.Folder, source.Original.Folder, StringComparison.OrdinalIgnoreCase))
            return Math.Clamp(ms, 0, recording.Duration);

        var edit = ReviewFiles.ReadEdit(recording.Folder);

        if (edit == null || edit.Sources.Count != recording.Frames.Count)
            throw new InvalidOperationException($"'{recording.Id}' has no readable Edit.json, so its times cannot be mapped to '{source.Original.Id}'.");

        var clips = recording.Frames.Select((s, i) => new Clip(s, s.Delay, edit.Sources[i])).ToList();
        return Clips.SourceTime(clips, Math.Clamp(ms, 0, recording.Duration));
    }

    internal static (int Width, int Height) SizeOf(Recording recording)
    {
        if (recording.Width > 0 && recording.Height > 0)
            return (recording.Width, recording.Height);

        throw new InvalidOperationException($"'{recording.Id}' has no frame size.");
    }
}
