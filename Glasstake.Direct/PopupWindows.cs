namespace Glasstake.Direct;

/// <summary>
/// Which top-level windows are popup menus, and a one-line list of the windows on screen for the error of a step whose
/// element was not found (docs/dogfood.md P11, P14). Pure, so it is tested without a desktop.
/// </summary>
public static class PopupWindows
{
    /// <summary>
    /// The Win32 class of a menu opened from a menu bar, by <c>TrackPopupMenu</c> or as a context menu.
    /// </summary>
    public const string Win32MenuClass = "#32768";

    /// <summary>
    /// True for the Win32 class of a popup window: a Win32 menu (<c>#32768</c>), or a Qt popup (a <c>QMenu</c>, a combo
    /// box list). Qt names its window classes after its version and the window's kind, e.g.
    /// <c>Qt5QWindowPopupDropShadowSaveBits</c>, <c>Qt5152QWindowPopupSaveBits</c> or <c>Qt6QWindowPopup</c>; its
    /// tooltips (<c>QWindowToolTip…</c>) are not popups here.
    /// </summary>
    public static bool IsPopupClass(string? win32Class) =>
        !string.IsNullOrEmpty(win32Class) &&
        (win32Class == Win32MenuClass || (win32Class.StartsWith("Qt", StringComparison.Ordinal) && win32Class.Contains("QWindowPopup", StringComparison.Ordinal)));

    /// <summary>
    /// True for a top-level window that is an open popup menu: UI Automation calls it a Menu, its Win32 class is a
    /// popup's (<see cref="IsPopupClass"/>), or UI Automation names Qt's menu widget as its class.
    /// </summary>
    /// <param name="controlType">The UIA control type without its prefix ("Menu", "Window").</param>
    /// <param name="win32Class">The window's Win32 class (GetClassName).</param>
    /// <param name="uiaClass">The UIA class name: Qt gives its widget class ("QMenu"), Win32 the window class.</param>
    public static bool IsPopupMenu(string? controlType, string? win32Class, string? uiaClass = null) =>
        controlType == "Menu" || IsPopupClass(win32Class) || uiaClass == "QMenu";

    /// <summary>
    /// The most windows listed by <see cref="Describe"/>; the rest are counted.
    /// </summary>
    public const int MaxListed = 12;

    private const int MaxTitle = 60;

    /// <summary>
    /// The visible top-level windows that matter for a step that did not find its element, front first: the app's own
    /// (with their UIA control type), popup windows of any program (a menu that belongs to another process), and the
    /// foreground window. Says where the cursor is, since a click lands there.
    /// </summary>
    public static string Describe(IReadOnlyList<TopLevelWindow> windows, (int X, int Y)? cursor)
    {
        var listed = windows.Take(MaxListed).Select(Describe).ToList();

        if (windows.Count > MaxListed)
            listed.Add($"{windows.Count - MaxListed} more");

        var text = "Top-level windows now, front first: " + (listed.Count == 0 ? "none of the app's" : string.Join("; ", listed));

        if (!windows.Any(a => a.Foreground))
            text += "; the foreground window is none of these";

        if (cursor is var (x, y))
            text += $"; cursor at {x},{y}";

        return text + ".";
    }

    private static string Describe(TopLevelWindow window)
    {
        var title = window.Title.Length > MaxTitle ? window.Title[..MaxTitle] + "…" : window.Title;
        var parts = new List<string> { window.ClassName.Length == 0 ? "(no class)" : window.ClassName };

        if (window.ControlType != null)
            parts.Add(window.ControlType);

        parts.Add($"pid {window.ProcessId}{(window.Ours ? "" : " (another program)")}");
        parts.Add($"\"{title}\"");

        if (window.Foreground)
            parts.Add("foreground");

        return string.Join(" ", parts);
    }
}

/// <summary>
/// A visible top-level window as <see cref="PopupWindows.Describe"/> lists it.
/// </summary>
/// <param name="ControlType">The UIA control type; null for windows of other programs, which are not asked (a hung
/// program would stall the call).</param>
/// <param name="Ours">The window belongs to the app's process family.</param>
public sealed record TopLevelWindow(string ClassName, string? ControlType, int ProcessId, string Title, bool Ours, bool Foreground);
