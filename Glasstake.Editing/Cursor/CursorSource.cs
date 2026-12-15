using Glasstake.Capture;
using Glasstake.Core;
using Glasstake.Direct;
using Glasstake.Editing.Shots;

namespace Glasstake.Editing.Cursor;

/// <summary>
/// Where a recording's cursor comes from (A4): the clicks of its take (filmed from a shot list), or the cursor track
/// of its hand recording (<see cref="CursorTrack"/>). Both live with the original of the edit chain and are moved into
/// the recording's time through its Edit.json, so cuts, folds and speed changes keep the clicks on their frames; a click
/// in a part that was cut is dropped.
/// </summary>
public static class CursorSource
{
    /// <summary>
    /// The cursor's motion in <paramref name="recording"/>'s time and pixels, null when there is nothing to show (a hand
    /// recording without a track, a take without clicks).
    /// </summary>
    public static CursorMotion? MotionFor(Recording recording, int smoothing)
    {
        if (Takes.Of(recording) is { } take)
        {
            var clicks = ClicksOf(take.Take, recording, take.Original);
            return clicks.Count == 0 ? null : CursorMotion.FromClicks(clicks, recording.Width, recording.Height, smoothing);
        }

        var original = OriginalOf(recording);

        if (CursorTrack.Load(original.Folder) is not { } track || track.Samples.Count == 0)
            return null;

        var map = TimeMap.Of(recording, original);
        var samples = track.Samples.Select(s => map.At(s.Ms) is { } ms ? s with { Ms = ms } : null).OfType<CursorSample>().ToList();
        var presses = track.Clicks.Select(s => map.At(s.Ms) is { } ms ? s with { Ms = ms } : null).OfType<CursorPress>().ToList();

        return samples.Count == 0 ? null : CursorMotion.FromTrack(new CursorTrack(samples, presses), smoothing);
    }

    /// <summary>
    /// What the cursor of <paramref name="recording"/> is made from, in a few words for the agent and Studio:
    /// "clicks", "track" or null for nothing.
    /// </summary>
    public static string? KindOf(Recording recording)
    {
        if (Takes.Of(recording) is not null)
            return "clicks";

        return CursorTrack.Load(OriginalOf(recording).Folder) is { Samples.Count: > 0 } ? "track" : null;
    }

    /// <summary>
    /// The clicks of a take's played click steps, in the recording's time. Takes filmed before clicks were recorded
    /// use the element's centre, shortly before the step's settle pause.
    /// </summary>
    internal static IReadOnlyList<CursorPress> ClicksOf(ShotTake take, Recording recording, Recording original)
    {
        var map = TimeMap.Of(recording, original);
        var clicks = new List<CursorPress>();

        foreach (var step in take.Steps.Where(w => w.Played && w.Action is ShotAction.Click or ShotAction.DoubleClick))
        {
            var click = step.Click ?? (step.Element is { } element ? new TakeClick(element.CenterX, element.CenterY, Math.Max(step.StartMs, step.EndMs - Math.Min(700, (step.EndMs - step.StartMs) / 2))) : null);

            if (click == null || map.At(click.Ms) is not { } ms)
                continue;

            clicks.Add(new CursorPress(ms, click.X, click.Y));

            if (step.Action == ShotAction.DoubleClick)
                clicks.Add(new CursorPress(ms + 120, click.X, click.Y, 2));
        }

        return clicks;
    }

    /// <summary>
    /// The original recording of <paramref name="recording"/>'s edit chain, or the recording itself.
    /// </summary>
    internal static Recording OriginalOf(Recording recording)
    {
        if (ReviewFiles.ReadEdit(recording.Folder)?.OriginalId is { Length: > 0 } id && Recording.Load(RecordingStore.FolderOf(id)) is { } original)
            return original;

        return recording;
    }
}

/// <summary>
/// Moves times of an original recording into an edit of it (see <see cref="Clips.EditRange"/>); the identity for the
/// original itself.
/// </summary>
internal sealed class TimeMap
{
    private readonly IReadOnlyList<Clip>? _clips;
    private readonly int _duration;

    private TimeMap(IReadOnlyList<Clip>? clips, int duration)
    {
        _clips = clips;
        _duration = duration;
    }

    public static TimeMap Of(Recording recording, Recording original)
    {
        if (string.Equals(recording.Folder, original.Folder, StringComparison.OrdinalIgnoreCase))
            return new TimeMap(null, recording.Duration);

        var edit = ReviewFiles.ReadEdit(recording.Folder);

        //An edit without its map: nothing can be placed.
        if (edit == null || edit.Sources.Count != recording.Frames.Count)
            return new TimeMap([], recording.Duration);

        return new TimeMap(recording.Frames.Select((s, i) => new Clip(s, s.Delay, edit.Sources[i])).ToList(), recording.Duration);
    }

    /// <summary>
    /// Where the original's moment <paramref name="ms"/> plays in the recording, null if that part was cut.
    /// </summary>
    public int? At(int ms)
    {
        if (_clips == null)
            return ms >= 0 && ms <= _duration ? ms : null;

        return Clips.EditRange(_clips, ms, ms + 1)?.StartMs;
    }
}
