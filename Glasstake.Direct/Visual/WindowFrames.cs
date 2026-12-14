namespace Glasstake.Direct.Visual;

/// <summary>
/// Takes a step frame from the live app: its frontmost visible window (a dialog the step opened, else the main window),
/// rendered with PrintWindow so other windows on screen never show.
/// </summary>
public static class WindowFrames
{
    /// <summary>
    /// Windows smaller than this (tooltips, popup shadows) are passed over while a bigger window of the app is open.
    /// </summary>
    private const int MinSide = 80;

    /// <summary>
    /// The app's frontmost window as a frame; null when it has no visible window or it cannot be rendered.
    /// </summary>
    public static Picture? Capture(int processId) => Capture([processId]);

    /// <summary>
    /// The frontmost window of any of the app's processes (a dialog of a helper process counts, see
    /// <see cref="Uia.ProcessIds"/>).
    /// </summary>
    public static Picture? Capture(IReadOnlyCollection<int> processIds)
    {
        //EnumWindows lists top-level windows in z-order, frontmost first; owned dialogs are top-level windows too.
        var windows = Native.TopLevelWindowsOf(processIds);

        Picture? small = null;

        foreach (var hwnd in windows)
        {
            var image = Crops.Render(hwnd);

            if (image == null)
                continue;

            if (image.PixelWidth >= MinSide && image.PixelHeight >= MinSide)
                return Picture.From(image);

            small ??= Picture.From(image);
        }

        return small;
    }
}
