using System.Globalization;
using System.IO;
using Glasstake.Direct.Visual;

namespace Glasstake.Direct.Capture;

/// <summary>
/// What a run does when the app's windows cannot be filmed (<see cref="CaptureRules"/>).
/// </summary>
public enum CaptureCheck
{
    /// <summary>
    /// <see cref="Fail"/> when the run stops at the first failed step (film, re-shoot, baseline), <see cref="Warn"/>
    /// when it keeps going (drift, check).
    /// </summary>
    Auto,

    /// <summary>
    /// The step fails with a message naming the window, so no black video or baseline is made silently.
    /// </summary>
    Fail,

    /// <summary>
    /// The run gets a warning (<see cref="ShotRun.Warning"/>); steps keep their status.
    /// </summary>
    Warn,

    Off
}

/// <summary>
/// A top-level window of the app that a recording cannot show.
/// </summary>
/// <param name="Affinity">The window's display affinity (<c>GetWindowDisplayAffinity</c>); 0 when only its frame
/// came out black.</param>
/// <param name="Black">True when a frame of the window came out (almost) uniformly black.</param>
public sealed record ExcludedWindow(string Title, string? ProcessName, uint Affinity, bool Black = false);

/// <summary>
/// Windows excluded from screen capture: password managers (KeePassXC), banking apps and DRM players set a display
/// affinity on their windows (<c>SetWindowDisplayAffinity</c>), so a recording shows them black (or not at all) while
/// they look normal on screen. Pure rules, testable without a desktop; <see cref="CaptureExclusion"/> reads the windows.
/// </summary>
public static class CaptureRules
{
    /// <summary>WDA_NONE: the window can be captured.</summary>
    public const uint None = 0x0;

    /// <summary>WDA_MONITOR: the window shows only on a monitor; captures get black instead.</summary>
    public const uint Monitor = 0x1;

    /// <summary>WDA_EXCLUDEFROMCAPTURE (Windows 10 2004+): the window is left out of captures entirely.</summary>
    public const uint ExcludeFromCapture = 0x11;

    /// <summary>
    /// A pixel counts as black when none of its channels is above this (dithering and compression noise stay below).
    /// </summary>
    public const int BlackLevel = 8;

    /// <summary>
    /// A frame is black when at least this share of its pixels is. A real window has a title bar, text or borders that
    /// are not black, even in a dark theme (dark backgrounds are around 30, not 8).
    /// </summary>
    public const double BlackShare = 0.995;

    /// <summary>
    /// True when the affinity keeps the window out of a recording (any value other than WDA_NONE: Windows may add
    /// flags, and every known one hides the content).
    /// </summary>
    public static bool Excludes(uint affinity) => affinity != None;

    /// <summary>
    /// The affinity's Windows name, as an author would search for it.
    /// </summary>
    public static string Name(uint affinity) => affinity switch
    {
        None => "WDA_NONE",
        Monitor => "WDA_MONITOR",
        ExcludeFromCapture => "WDA_EXCLUDEFROMCAPTURE",
        _ => string.Create(CultureInfo.InvariantCulture, $"0x{affinity:X}")
    };

    /// <summary>
    /// True when the frame is (almost) uniformly black: what a recording of a protected window shows. A frame of
    /// another single color (a white splash screen) is not black.
    /// </summary>
    public static bool IsBlack(Picture frame)
    {
        var pixels = frame.Pixels;
        var total = frame.Width * frame.Height;
        var allowed = (long)Math.Floor(total * (1 - BlackShare));
        var other = 0L;

        for (var i = 0; i < pixels.Length; i += 4)
        {
            if (pixels[i] <= BlackLevel && pixels[i + 1] <= BlackLevel && pixels[i + 2] <= BlackLevel)
                continue;

            if (++other > allowed)
                return false;
        }

        return true;
    }

    /// <summary>
    /// How an app lets the user allow capture again, for apps known to exclude their windows. Keyed by process name
    /// without ".exe", lower case. KeePassXC (2.7+): the command-line option is what a run needs (dogfood F37, P20); its
    /// View menu item "Allow Screen Capture" (2.7.5+) is not kept when the app restarts, so a run would not see it.
    /// </summary>
    private static readonly Dictionary<string, string> Settings = new(StringComparer.OrdinalIgnoreCase)
    {
        ["keepassxc"] = "KeePassXC allows it when started with the command-line option --allow-screencapture: add it to the shot list's app.arguments " +
                        "(glasstake inspect: --args \"--allow-screencapture\"). Its menu item View > \"Allow Screen Capture\" is not kept after a restart."
    };

    /// <summary>
    /// The app's own setting for screen capture, or a general hint.
    /// </summary>
    public static string Hint(string? processName)
    {
        var key = processName == null ? null : Path.GetFileNameWithoutExtension(processName);

        return key != null && Settings.TryGetValue(key, out var hint)
            ? hint
            : "Password managers, banking apps and video players often have a setting that allows screen capture (look under security or privacy).";
    }

    /// <summary>
    /// One message for the windows that cannot be filmed; null when there are none. Names each window, its affinity
    /// and the app's setting, and says what it means for the video.
    /// </summary>
    public static string? Message(IReadOnlyList<ExcludedWindow> windows)
    {
        if (windows.Count == 0)
            return null;

        var parts = windows.Select(Describe).ToList();
        var app = windows.Select(s => s.ProcessName).FirstOrDefault(f => f != null);
        var what = windows.All(a => a.Black && !Excludes(a.Affinity))
            ? "A recording would show black instead of the app (it may protect its content)."
            : "A recording would show black (or nothing) instead of the app.";

        return $"{string.Join("; ", parts)}. {what} {Hint(app)} Then run again.";
    }

    private static string Describe(ExcludedWindow window)
    {
        var name = window.ProcessName == null ? $"\"{window.Title}\"" : $"\"{window.Title}\" ({window.ProcessName})";

        return Excludes(window.Affinity)
            ? $"The window {name} is excluded from screen capture (display affinity {Name(window.Affinity)})"
            : $"The window {name} came out black when captured";
    }
}
