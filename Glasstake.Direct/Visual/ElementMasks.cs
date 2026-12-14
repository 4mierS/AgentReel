using System.Text.Json.Serialization;
using System.Windows.Automation;

namespace Glasstake.Direct.Visual;

/// <summary>
/// Where the element of an element mask was in one step frame, recorded when the frame was taken (steps.json), so a
/// later compare needs no live app.
/// </summary>
/// <param name="Mask">The mask's key (<see cref="VisualMask.Key"/>): which mask the bounds belong to.</param>
/// <param name="Bounds">The element's bounds in frame pixels (relative to the frame's top-left corner, not clipped,
/// no padding); null when it was not found in the frame.</param>
/// <param name="Note">Why there are no bounds ("not found", "in another window").</param>
public sealed record MaskElement(string Mask, Box? Bounds, string? Note = null);

/// <summary>
/// A mask as applied to one step: where it hid pixels in the baseline frame and in this run's frame (frame pixels,
/// padded and clipped). Listed per step in visual.json.
/// </summary>
/// <param name="Mask">The mask's key: its name, its locator, or its pixel box.</param>
public sealed record MaskedArea(string Mask, Box? Before, Box? After);

/// <summary>
/// Element masks: a mask that names a locator instead of pixels, so it follows its element when the layout moves
/// (a file list's dates, benchmark numbers, a clock). The player records the element's bounds next to every step frame
/// (<see cref="Locate"/>); the compare masks the element where it was in the baseline frame and where it is in this
/// run's frame (<see cref="Resolve"/>).
/// </summary>
public static class ElementMasks
{
    /// <summary>
    /// The element masks of <paramref name="masks"/> that apply to <paramref name="stepId"/>, one per key.
    /// </summary>
    public static IReadOnlyList<VisualMask> For(IEnumerable<VisualMask>? masks, string stepId) =>
        (masks ?? []).Where(w => w.Element != null && w.AppliesTo(stepId)).DistinctBy(d => d.Key, StringComparer.Ordinal).ToList();

    /// <summary>
    /// Finds the elements of <paramref name="masks"/> in the live app and returns their bounds relative to the window
    /// the step frame shows (<paramref name="frameWindow"/>, its top-left corner at <paramref name="frameX"/>,
    /// <paramref name="frameY"/> on screen). An element in another window than the frame's is not in the frame.
    /// Needs a desktop; one walk of the app's elements for all masks.
    /// </summary>
    internal static IReadOnlyList<MaskElement> Locate(Uia uia, IReadOnlyList<VisualMask> masks, IntPtr frameWindow, int frameX, int frameY)
    {
        if (masks.Count == 0)
            return [];

        var elements = uia.Elements();
        var found = new List<MaskElement>();

        foreach (var mask in masks)
        {
            var match = LocatorMatcher.Best(mask.Element!, elements.Select(s => s.Info));

            if (match == null)
            {
                found.Add(new MaskElement(mask.Key, null, "not found"));
                continue;
            }

            var live = elements.First(f => ReferenceEquals(f.Info, match.Element));

            try
            {
                if (live.TopWindow.Current.NativeWindowHandle != frameWindow.ToInt32())
                {
                    found.Add(new MaskElement(mask.Key, null, $"in another window (\"{live.Info.WindowTitle}\") than the frame shows"));
                    continue;
                }

                var screen = live.Element.Current.BoundingRectangle;

                if (screen.IsEmpty || double.IsInfinity(screen.Width))
                {
                    found.Add(new MaskElement(mask.Key, null, "has no bounds (off screen)"));
                    continue;
                }

                found.Add(new MaskElement(mask.Key, new Box((int)Math.Round(screen.X) - frameX, (int)Math.Round(screen.Y) - frameY, (int)Math.Round(screen.Width), (int)Math.Round(screen.Height))));
            }
            catch (ElementNotAvailableException)
            {
                found.Add(new MaskElement(mask.Key, null, "closed while the frame was taken"));
            }
        }

        return found;
    }

    /// <summary>
    /// The pixel boxes <paramref name="mask"/> hides in one step's compare, from the bounds recorded with the two frames.
    /// The element is masked where it was in the baseline and where it is now (the compare is pixel by pixel, so both
    /// places are ignored in both frames). A warning says when the element is missing from a frame or a frame has no
    /// bounds for the mask (taken before the mask existed).
    /// </summary>
    public static (MaskedArea Area, IReadOnlyList<Box> Boxes, string? Warning) Resolve(VisualMask mask, StepFrame? before, StepFrame? after, int width, int height)
    {
        if (mask.Element == null)
        {
            var box = Clip(new Box(mask.X, mask.Y, mask.Width, mask.Height), width, height);
            return (new MaskedArea(mask.Key, box, box), box is { } b ? [b] : [], null);
        }

        var was = Recorded(before, mask.Key);
        var now = Recorded(after, mask.Key);
        var beforeBox = was?.Bounds is { } wb ? Clip(Pad(wb, mask.Padding), width, height) : null;
        var afterBox = now?.Bounds is { } nb ? Clip(Pad(nb, mask.Padding), width, height) : null;

        var label = $"Mask \"{mask.Key}\"";
        string? warning = (was, now) switch
        {
            (_, null) when after != null => $"{label}: this run did not record where its element is (the mask was not known when the run played), so it was masked only where the baseline had it.",
            (null, _) when before != null => $"{label}: the baseline frame has no bounds for its element (taken before the mask existed), so it was masked only where it is now; run the baseline again to record them.",
            ({ Bounds: null }, { Bounds: null }) => $"{label}: its element was not found in either frame{Why(now.Note)}, so nothing was masked.",
            (_, { Bounds: null }) => $"{label}: its element was not found in this run's frame{Why(now.Note)}; masked where it was in the baseline.",
            ({ Bounds: null }, _) => $"{label}: its element was not found in the baseline frame{Why(was.Note)}; masked where it is now.",
            _ => null
        };

        //Bounds recorded but entirely outside the frame.
        if (warning == null && beforeBox == null && afterBox == null)
            warning = $"{label}: its element lies outside the frame, so nothing was masked.";

        var boxes = new List<Box>();

        if (beforeBox is { } bb)
            boxes.Add(bb);

        if (afterBox is { } ab && ab != beforeBox)
            boxes.Add(ab);

        return (new MaskedArea(mask.Key, beforeBox, afterBox), boxes, warning);
    }

    private static string Why(string? note) => string.IsNullOrEmpty(note) || note == "not found" ? "" : $" ({note})";

    private static MaskElement? Recorded(StepFrame? frame, string key) =>
        frame?.Elements?.LastOrDefault(f => string.Equals(f.Mask, key, StringComparison.Ordinal));

    /// <summary>
    /// Grows the box by <paramref name="padding"/> on every side; a negative padding shrinks it (masks the text of a
    /// field but keeps its border compared).
    /// </summary>
    public static Box Pad(Box box, int padding) =>
        new(box.X - padding, box.Y - padding, Math.Max(0, box.Width + 2 * padding), Math.Max(0, box.Height + 2 * padding));

    /// <summary>
    /// The part of the box inside a frame of the given size; null when nothing is left.
    /// </summary>
    public static Box? Clip(Box box, int width, int height)
    {
        var left = Math.Max(0, box.X);
        var top = Math.Max(0, box.Y);
        var right = Math.Min(width, box.X + box.Width);
        var bottom = Math.Min(height, box.Y + box.Height);

        return right <= left || bottom <= top ? null : new Box(left, top, right - left, bottom - top);
    }
}
