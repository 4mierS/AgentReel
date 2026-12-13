namespace Glasstake.Direct.Setup;

/// <summary>
/// A screen as the window fitter sees it: its work area (without the taskbar) in physical pixels on the virtual
/// desktop, whether it is the primary screen, and its DPI.
/// </summary>
public sealed record ScreenArea(Box WorkArea, bool Primary, int Dpi = 96);

public enum FitStatus
{
    /// <summary>The shot list asks for no size (or fitting is off); the window was only measured.</summary>
    Measured,
    /// <summary>The window has the wanted client size.</summary>
    Fitted,
    /// <summary>No screen is big enough for the wanted size; the window was left as it was.</summary>
    TooSmall,
    /// <summary>The window was resized but did not end up at the wanted size (a minimum or maximum size of the app).</summary>
    Failed
}

/// <summary>
/// What the window fitter did before the shot list played.
/// </summary>
/// <param name="Wanted">The size the shot list asks for; null when it asks for none.</param>
/// <param name="Actual">The window's client size when step 1 started (what a baseline records).</param>
/// <param name="Note">Why the size or scale differs from the baseline, for the run's warning; null when all is well.</param>
public sealed record WindowFit(FitStatus Status, WindowSize? Wanted, WindowSize? Actual, string? Note = null);

/// <summary>
/// Where the window goes: the screen and the outer rectangle (what SetWindowPos takes).
/// </summary>
public sealed record WindowPlan(Box Outer, int Screen, bool Moved);

/// <summary>
/// The geometry of fitting an app window to the baseline's client size: pure math, so it is tested without a desktop.
/// </summary>
public static class WindowPlacement
{
    /// <summary>
    /// The outer window size that gives <paramref name="wanted"/> as the client area, keeping the frame (title bar,
    /// borders, menu) the window has now: outer minus client of the current window.
    /// </summary>
    public static (int Width, int Height) OuterSize(WindowSize wanted, Box windowNow, Box clientNow) =>
        (wanted.Width + Math.Max(0, windowNow.Width - clientNow.Width), wanted.Height + Math.Max(0, windowNow.Height - clientNow.Height));

    /// <summary>
    /// Picks the screen and the rectangle for a window of <paramref name="outer"/> size.
    /// Order of screens: those whose DPI matches the baseline before others (the app lays out the same), then a
    /// non-primary screen when <paramref name="avoidPrimary"/> (the primary screen may show private things and is not
    /// filmed on a desk machine), then the screen the window is on now, then the biggest. A window that already fits
    /// where it is stays there; a moved or too large one is centered in the work area.
    /// Null when no screen's work area is big enough.
    /// </summary>
    /// <param name="windowNow">The window's outer rectangle now.</param>
    /// <param name="current">Index of the screen the window is on now.</param>
    /// <param name="dpi">The baseline's DPI, when known.</param>
    public static WindowPlan? Plan((int Width, int Height) outer, Box windowNow, IReadOnlyList<ScreenArea> screens, int current, bool avoidPrimary, int? dpi = null)
    {
        var candidates = screens
            .Select((s, i) => (Screen: s, Index: i))
            .Where(w => w.Screen.WorkArea.Width >= outer.Width && w.Screen.WorkArea.Height >= outer.Height)
            .OrderByDescending(o => dpi != null && o.Screen.Dpi == dpi)
            .ThenByDescending(o => avoidPrimary && !o.Screen.Primary)
            .ThenByDescending(o => o.Index == current)
            .ThenByDescending(o => (long)o.Screen.WorkArea.Width * o.Screen.WorkArea.Height)
            .ThenBy(o => o.Index)
            .ToList();

        if (candidates.Count == 0)
            return null;

        var (screen, index) = candidates[0];
        var area = screen.WorkArea;
        var stay = new Box(windowNow.X, windowNow.Y, outer.Width, outer.Height);

        if (index == current && Inside(stay, area))
            return new WindowPlan(stay, index, false);

        var centered = new Box(area.X + (area.Width - outer.Width) / 2, area.Y + (area.Height - outer.Height) / 2, outer.Width, outer.Height);
        return new WindowPlan(centered, index, index != current);
    }

    /// <summary>
    /// The screen that holds most of <paramref name="window"/> (the one Windows calls its monitor); 0 when none does.
    /// </summary>
    public static int ScreenOf(Box window, IReadOnlyList<ScreenArea> screens)
    {
        var best = 0;
        long most = -1;

        for (var i = 0; i < screens.Count; i++)
        {
            var area = Overlap(window, screens[i].WorkArea);

            if (area > most)
            {
                most = area;
                best = i;
            }
        }

        return best;
    }

    /// <summary>
    /// Why the screens cannot hold the window, in a sentence for the run's warning.
    /// </summary>
    public static string TooSmallNote(WindowSize wanted, (int Width, int Height) outer, IReadOnlyList<ScreenArea> screens)
    {
        var biggest = screens.OrderByDescending(o => (long)o.WorkArea.Width * o.WorkArea.Height).FirstOrDefault();
        var largest = biggest == null ? "no screen was found" : $"the biggest screen's work area is {biggest.WorkArea.Width}×{biggest.WorkArea.Height} px";

        return $"The app window needs {outer.Width}×{outer.Height} px for the baseline's client size {wanted.Width}×{wanted.Height}, but {largest}. " +
               "The window was left as it is, so step frames will not match the baseline: use a runner with a bigger screen (or set its resolution), or take the baseline at a smaller window size.";
    }

    /// <summary>
    /// The verdict after resizing: fitted when the client size matches; a note when the screen scale differs from the
    /// baseline's (the app lays out differently, so frames do not compare pixel for pixel even at the same size).
    /// </summary>
    public static WindowFit Verdict(WindowSize wanted, WindowSize actual)
    {
        string? scale = wanted.Dpi != null && actual.Dpi != null && wanted.Dpi != actual.Dpi
            ? $"The screen scale differs from the baseline ({actual.Dpi * 100 / 96} % now, {wanted.Dpi * 100 / 96} % in the baseline), so the app lays out differently and step frames will not match pixel for pixel. Run at the baseline's scale, or take a new baseline."
            : null;

        if (actual.Width == wanted.Width && actual.Height == wanted.Height)
            return new WindowFit(FitStatus.Fitted, wanted, actual, scale);

        var note = $"The app window could not be resized to the baseline's client size {wanted.Width}×{wanted.Height} px; it is {actual.Width}×{actual.Height} px (the app may limit its size), so step frames will not match the baseline.";
        return new WindowFit(FitStatus.Failed, wanted, actual, scale == null ? note : note + " " + scale);
    }

    private static bool Inside(Box inner, Box outer) =>
        inner.X >= outer.X && inner.Y >= outer.Y && inner.X + inner.Width <= outer.X + outer.Width && inner.Y + inner.Height <= outer.Y + outer.Height;

    private static long Overlap(Box a, Box b)
    {
        var width = Math.Min(a.X + a.Width, b.X + b.Width) - Math.Max(a.X, b.X);
        var height = Math.Min(a.Y + a.Height, b.Y + b.Height) - Math.Max(a.Y, b.Y);
        return width <= 0 || height <= 0 ? 0 : (long)width * height;
    }
}
