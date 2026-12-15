using Glasstake.Export;

namespace Glasstake.Editing.Cursor;

/// <summary>
/// Splits frames where the cursor moves or a click effect plays (A4). A take keeps one frame for as long as the screen
/// does not change, but a cursor gliding over a still screen needs a new picture every few milliseconds. Each frame that
/// overlaps a busy time is cut into pieces of <c>stepMs</c> (same file, shorter delays); the total duration stays
/// exactly the same, and frames outside busy times stay whole.
/// </summary>
public static class CursorFrames
{
    /// <param name="busy">Busy times in export time, merged and in order (<see cref="CursorMotion.Busy"/>).</param>
    /// <param name="stepMs">Length of one piece; no piece is shorter than half of it unless its whole frame is.</param>
    public static IReadOnlyList<ExportFrame> Split(IReadOnlyList<ExportFrame> frames, IReadOnlyList<(int StartMs, int EndMs)> busy, int stepMs)
    {
        if (busy.Count == 0)
            return frames;

        stepMs = Math.Max(2, stepMs);
        var least = stepMs / 2;
        var result = new List<ExportFrame>(frames.Count);
        var time = 0;
        var next = 0;

        foreach (var frame in frames)
        {
            if (frame.DelayMs <= 0)
            {
                result.Add(frame);
                continue;
            }

            var end = time + frame.DelayMs;
            var at = time;

            while (at < end)
            {
                while (next < busy.Count && busy[next].EndMs <= at)
                    next++;

                int cut;

                if (next < busy.Count && busy[next].StartMs <= at)
                    cut = at + stepMs;
                else
                    cut = next < busy.Count ? busy[next].StartMs : end;

                cut = Math.Max(cut, at + least);

                if (end - cut < least)
                    cut = end;

                cut = Math.Min(cut, end);
                result.Add(frame with { DelayMs = cut - at });
                at = cut;
            }

            time = end;
        }

        return result;
    }
}
