using System.Diagnostics;
using System.Runtime.InteropServices;
using Glasstake.Direct.Processes;
using Glasstake.Direct.Visual;

namespace Glasstake.Direct.Capture;

/// <summary>
/// Finds the app's windows that a recording cannot show (<see cref="CaptureRules"/>): first by their display affinity,
/// which costs nothing, then by rendering a window once and testing for an all-black frame.
/// </summary>
public static partial class CaptureExclusion
{
    /// <summary>
    /// Windows smaller than this (tooltips, menu shadows) are not rendered for the black test.
    /// </summary>
    private const int MinSide = 80;

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetWindowDisplayAffinity(IntPtr hwnd, out uint affinity);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsIconic(IntPtr hwnd);

    private const int DwmCloaked = 14;

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);

    /// <summary>
    /// Hidden by the window manager while "visible" (another virtual desktop, a suspended app's frame): renders black.
    /// </summary>
    private static bool IsCloaked(IntPtr hwnd) => DwmGetWindowAttribute(hwnd, DwmCloaked, out var cloaked, sizeof(int)) == 0 && cloaked != 0;

    /// <summary>
    /// The display affinity of a window; null when Windows does not say (the window is gone).
    /// </summary>
    public static uint? AffinityOf(IntPtr hwnd) => GetWindowDisplayAffinity(hwnd, out var affinity) ? affinity : null;

    /// <summary>
    /// The visible top-level windows of the processes whose display affinity keeps them out of a recording.
    /// </summary>
    public static IReadOnlyList<ExcludedWindow> ByAffinity(IReadOnlyCollection<int> processIds) =>
        Native.TopLevelWindowsOf(processIds)
            .Select(s => (Window: s, Affinity: AffinityOf(s)))
            .Where(w => w.Affinity is { } affinity && CaptureRules.Excludes(affinity))
            .Select(s => Describe(s.Window, s.Affinity!.Value, false))
            .ToList();

    /// <summary>
    /// Renders the window and tests for a black frame. A window that just opened may not have painted yet, so a black
    /// frame is rendered once more after <paramref name="retryMs"/> before it counts. Null when the window is fine,
    /// minimized, cloaked, too small, or cannot be rendered.
    /// </summary>
    public static ExcludedWindow? ByFrame(IntPtr hwnd, int retryMs = 400)
    {
        if (IsIconic(hwnd) || IsCloaked(hwnd) || !IsBlack(hwnd))
            return null;

        Thread.Sleep(retryMs);
        return IsBlack(hwnd) ? Describe(hwnd, 0, true) : null;
    }

    /// <summary>
    /// A note for inspect and draft: the app's windows that a recording would not show, in a sentence; null when all
    /// can be filmed (or the app is not running). Only the affinity is read, nothing is rendered. Never throws.
    /// </summary>
    public static string? Note(int processId)
    {
        try
        {
            var family = new ProcessFamily(processId);
            return CaptureRules.Message(ByAffinity(family.Ids()));
        }
        catch (Exception ex) when (IsNativeFailure(ex))
        {
            return null;
        }
    }

    /// <summary>
    /// <see cref="Note(int)"/> for the app whose window has this title (a draft names its app so).
    /// </summary>
    public static string? NoteForWindow(string? windowTitle)
    {
        try
        {
            return string.IsNullOrWhiteSpace(windowTitle) || Uia.FindProcessByTitle(windowTitle) is not { } id ? null : Note(id);
        }
        catch (Exception ex) when (IsNativeFailure(ex) || ex is InvalidOperationException or System.Windows.Automation.ElementNotAvailableException)
        {
            return null;
        }
    }

    internal static bool IsNativeFailure(Exception ex) =>
        ex is DllNotFoundException or EntryPointNotFoundException or ExternalException or ArgumentException or InvalidOperationException or UnauthorizedAccessException;

    private static bool IsBlack(IntPtr hwnd)
    {
        var image = Crops.Render(hwnd);

        if (image == null || image.PixelWidth < MinSide || image.PixelHeight < MinSide)
            return false;

        return CaptureRules.IsBlack(Picture.From(image));
    }

    private static ExcludedWindow Describe(IntPtr hwnd, uint affinity, bool black)
    {
        var title = Native.TitleOf(hwnd);
        return new ExcludedWindow(string.IsNullOrWhiteSpace(title) ? "(untitled)" : title, ProcessNameOf(Native.ProcessIdOf(hwnd)), affinity, black);
    }

    private static string? ProcessNameOf(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            return process.ProcessName + ".exe";
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }
}

/// <summary>
/// The capture check of one shot list run: after each played step, the app's windows are checked
/// (<see cref="CaptureExclusion"/>). Filming fails the step; a drift check gets a warning instead. Each window is
/// rendered for the black test once, the affinity is read at every step (an app can set it at any time).
/// </summary>
internal sealed class CaptureGuard(CaptureCheck mode)
{
    private readonly HashSet<IntPtr> _rendered = [];

    public CaptureCheck Mode => mode;

    /// <summary>
    /// The first problem a warn-mode run saw.
    /// </summary>
    public string? Warning { get; private set; }

    public static CaptureGuard For(ShotRunOptions options) =>
        new(options.CaptureCheck == CaptureCheck.Auto ? options.ContinueOnError ? CaptureCheck.Warn : CaptureCheck.Fail : options.CaptureCheck);

    /// <summary>
    /// The step's result after the check: failed with the message in fail mode, unchanged otherwise. A step that did
    /// not play, or a check that cannot run (no desktop), changes nothing.
    /// </summary>
    public StepResult Check(Uia uia, StepResult result)
    {
        if (mode == CaptureCheck.Off || result.Status != StepStatus.Done)
            return result;

        string? problem;

        try
        {
            problem = CaptureRules.Message(Find(uia.ProcessIds));
        }
        catch (Exception ex) when (CaptureExclusion.IsNativeFailure(ex))
        {
            return result;
        }

        if (problem == null)
            return result;

        if (mode == CaptureCheck.Fail)
            return result with { Status = StepStatus.Failed, Error = problem };

        Warning ??= problem;
        return result;
    }

    /// <summary>
    /// The run with the warning added (warn mode).
    /// </summary>
    public ShotRun Annotate(ShotRun run) => Warning == null ? run : run with { CaptureWarning = Warning };

    private IReadOnlyList<ExcludedWindow> Find(IReadOnlyCollection<int> processIds)
    {
        var excluded = CaptureExclusion.ByAffinity(processIds);

        if (excluded.Count > 0)
            return excluded;

        //No affinity, but a window can still come out black (protected video, a renderer that refuses capture).
        foreach (var hwnd in Native.TopLevelWindowsOf(processIds))
        {
            if (!_rendered.Add(hwnd))
                continue;

            if (CaptureExclusion.ByFrame(hwnd) is { } black)
                return [black];
        }

        return [];
    }
}
