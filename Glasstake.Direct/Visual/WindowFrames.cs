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
    public static Picture? Capture(IReadOnlyCollection<int> processIds) => CaptureWindow(processIds)?.Frame;

    /// <summary>
    /// The frontmost window of any of the app's processes as a frame, with the window it shows.
    /// </summary>
    public static (Picture Frame, IntPtr Window)? CaptureWindow(IReadOnlyCollection<int> processIds)
    {
        //EnumWindows lists top-level windows in z-order, frontmost first; owned dialogs are top-level windows too.
        var windows = Native.TopLevelWindowsOf(processIds);

        (Picture, IntPtr)? small = null;

        foreach (var hwnd in windows)
        {
            var image = Crops.Render(hwnd);

            if (image == null)
                continue;

            if (image.PixelWidth >= MinSide && image.PixelHeight >= MinSide)
                return (Picture.From(image), hwnd);

            small ??= (Picture.From(image), hwnd);
        }

        return small;
    }

    /// <summary>
    /// A step frame plus the bounds of the step's element masks in it (<see cref="ElementMasks"/>), so visual drift
    /// can mask those elements later without the app, and the text caret (<see cref="TextCaret"/>, a
    /// <see cref="FrameRecord"/>). Both are taken right after the frame.
    /// </summary>
    internal static (Picture Frame, IReadOnlyList<MaskElement> Elements)? CaptureStep(Uia uia, IReadOnlyList<VisualMask> masks)
    {
        if (CaptureWindow(uia.ProcessIds) is not var (frame, hwnd))
            return null;

        if (!Crops.WindowOrigin(hwnd, out var x, out var y))
            return (frame, []);

        var (caret, focus) = TextCaret.Locate(uia, hwnd, x, y);
        return (frame, new FrameRecord(masks.Count == 0 ? [] : ElementMasks.Locate(uia, masks, hwnd, x, y), caret, focus));
    }
}
