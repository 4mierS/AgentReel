using System.Text.RegularExpressions;

namespace Glasstake.Direct.Inspect;

/// <summary>
/// An element as the matcher sees it (<see cref="ElementInfo"/>), plus what UI Automation says about its state.
/// Null states are unknown (the element went away while it was read).
/// </summary>
public sealed record InspectedElement(ElementInfo Info, bool? Enabled = null, bool? Offscreen = null);

/// <summary>
/// One element of an inspect report: what the matcher sees, the locator Glasstake suggests for a shot list, and
/// whether that locator finds this very element again.
/// </summary>
/// <param name="Depth">Levels below its window (0 = a direct child of the window).</param>
/// <param name="Finds">True when <see cref="LocatorMatcher.Best"/> with <see cref="Locator"/> picks this element.</param>
/// <param name="Notes">Warnings for the author: duplicated or empty names and ids, positional ids, disabled.</param>
public sealed record InspectEntry(
    string Window,
    int Depth,
    string ControlType,
    string? Name,
    string? AutomationId,
    string? ClassName,
    IReadOnlyList<string> Path,
    Box Bounds,
    bool? Enabled,
    bool? Offscreen,
    Locator Locator,
    bool Finds,
    IReadOnlyList<string> Notes);

/// <summary>
/// The UI Automation tree of one app as Glasstake's matcher sees it (same providers, same window enumeration as a
/// shot list run), with a suggested locator per element. Shared by <c>glasstake inspect</c> and MCP <c>inspect_app</c>.
/// </summary>
/// <param name="Total">Elements the walk found (before the depth limit); <see cref="Uia.MaxElements"/> at most.</param>
/// <param name="Clicked">The click path played before the walk (menu items, buttons), in order.</param>
public sealed record InspectReport(
    int ProcessId,
    string? ProcessName,
    IReadOnlyList<string> Windows,
    IReadOnlyList<string> Clicked,
    int Total,
    int? Depth,
    bool Truncated,
    IReadOnlyList<InspectEntry> Elements)
{
    /// <summary>
    /// Set when windows of the app are excluded from screen capture (<see cref="Capture.CaptureExclusion"/>).
    /// </summary>
    public string? CaptureNote { get; init; }
}

/// <summary>
/// Builds an <see cref="InspectReport"/> from the walked elements and suggests locators. Pure, so the rules are
/// testable without a desktop.
/// </summary>
public static partial class Inspector
{
    /// <summary>
    /// Win32 menu items get automation ids from the proxy that may only be positions ("Item 3"); a new entry above
    /// them shifts the id to another item (dogfood F8/P5). Such ids are not suggested.
    /// </summary>
    [GeneratedRegex(@"^(Item\s*)?\d+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PositionalId();

    public static bool IsPositionalId(string? id, string controlType) =>
        id != null && controlType is "MenuItem" or "ListItem" or "TabItem" or "TreeItem" or "DataItem" && PositionalId().IsMatch(id);

    /// <summary>
    /// The report of <paramref name="elements"/> as walked by <see cref="Uia.Elements"/> (windows in their order, the
    /// main window first). <paramref name="depth"/> limits the levels below each window; null shows all.
    /// </summary>
    public static InspectReport Build(int processId, string? processName, IReadOnlyList<InspectedElement> elements, IReadOnlyList<string>? clicked = null, int? depth = null)
    {
        var infos = elements.Select(s => s.Info).ToList();
        var main = MainWindow(infos);
        var windows = infos.Select(s => s.WindowTitle).Distinct(StringComparer.Ordinal).OrderBy(o => o != main).ToList();

        var entries = new List<InspectEntry>();

        //The main window first; the walk's own order otherwise (a modal dialog can come first in it).
        foreach (var element in elements.OrderBy(o => o.Info.WindowTitle != main))
        {
            var info = element.Info;
            var level = Math.Max(0, info.Path.Count);

            if (depth != null && level > depth)
                continue;

            var (locator, finds) = Suggest(info, infos, main);
            entries.Add(new InspectEntry(info.WindowTitle, level, info.ControlType, info.Name, info.AutomationId, info.ClassName, info.Path, info.Bounds,
                element.Enabled, element.Offscreen, locator, finds, NotesOf(element, infos, finds)));
        }

        return new InspectReport(processId, processName, windows, clicked ?? [], elements.Count, depth, elements.Count >= Uia.MaxElements, entries);
    }

    /// <summary>
    /// The locator an author would write for <paramref name="element"/>, as plain as it can be while
    /// <see cref="LocatorMatcher.Best"/> still picks this element among <paramref name="all"/>: the automation id
    /// when the app sets a unique, non-positional one, else name and control type, else only the control type (found
    /// when it is the only one of its type in the window). The window is named for elements outside the main window
    /// (dialogs), then the class when that is what tells it apart. Finds is false when no such locator picks it.
    /// </summary>
    public static (Locator Locator, bool Finds) Suggest(ElementInfo element, IReadOnlyList<ElementInfo> all, string? mainWindow = null)
    {
        mainWindow ??= MainWindow(all);

        var window = element.WindowTitle != mainWindow && !string.IsNullOrEmpty(element.WindowTitle) ? element.WindowTitle : null;
        var sameWindow = all.Where(w => w.WindowTitle == element.WindowTitle).ToList();

        var useId = element.AutomationId != null && !IsPositionalId(element.AutomationId, element.ControlType) &&
                    sameWindow.Count(c => c.AutomationId == element.AutomationId) == 1;

        var basic = useId ? new Locator(element.AutomationId, ControlType: element.ControlType, Window: window)
            : element.Name != null ? new Locator(Name: element.Name, ControlType: element.ControlType, Window: window)
            : new Locator(ControlType: element.ControlType, Window: window);

        //Plain first; then narrowed until the matcher picks this element.
        Locator[] tries =
        [
            basic,
            basic with { Window = element.WindowTitle.Length > 0 ? element.WindowTitle : null },
            basic with { Window = element.WindowTitle.Length > 0 ? element.WindowTitle : null, ClassName = element.ClassName }
        ];

        foreach (var locator in tries.Distinct())
        {
            if (ReferenceEquals(LocatorMatcher.Best(locator, all)?.Element, element))
                return (locator, true);
        }

        return (basic, false);
    }

    /// <summary>
    /// The app's main window: the biggest one, measured by the extent of its elements (bounds are relative to their
    /// window). Not the first one walked: while a modal dialog is open, it often comes first. Ties go to the first.
    /// </summary>
    public static string? MainWindow(IReadOnlyList<ElementInfo> all)
    {
        string? main = null;
        long biggest = -1;

        foreach (var window in all.GroupBy(g => g.WindowTitle, StringComparer.Ordinal))
        {
            var extent = (long)Math.Max(0, window.Max(m => m.Bounds.X + m.Bounds.Width)) * Math.Max(0, window.Max(m => m.Bounds.Y + m.Bounds.Height));

            if (extent > biggest)
                (main, biggest) = (window.Key, extent);
        }

        return main;
    }

    private static List<string> NotesOf(InspectedElement element, IReadOnlyList<ElementInfo> all, bool finds)
    {
        var info = element.Info;
        var notes = new List<string>();
        var sameWindow = all.Where(w => w.WindowTitle == info.WindowTitle).ToList();

        if (info.Name == null && info.AutomationId == null)
            notes.Add("no name and no automation id");

        if (info.AutomationId != null && sameWindow.Count(c => c.AutomationId == info.AutomationId) is > 1 and var ids)
            notes.Add($"automation id shared by {ids} elements");

        if (info.Name != null && sameWindow.Count(c => c.ControlType == info.ControlType && LocatorMatcher.Normalize(c.Name).Equals(LocatorMatcher.Normalize(info.Name), StringComparison.OrdinalIgnoreCase)) is > 1 and var names)
            notes.Add($"name shared by {names} {info.ControlType} elements");

        if (IsPositionalId(info.AutomationId, info.ControlType))
            notes.Add("automation id looks like a position (not suggested)");

        if (!finds)
            notes.Add("ambiguous: the matcher picks another element for this locator");

        if (element.Enabled == false)
            notes.Add("disabled");

        if (element.Offscreen == true)
            notes.Add("offscreen");

        return notes;
    }

    /// <summary>
    /// The segments of a click path like "View>Word wrap".
    /// </summary>
    public static IReadOnlyList<string> ParsePath(string path)
    {
        var segments = path.Split('>', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

        if (segments.Length == 0)
            throw new ArgumentException($"The click path \"{path}\" is empty. Write it like \"View>Word wrap\".");

        return segments;
    }

    /// <summary>
    /// The locators tried for one segment of a click path, in order: a menu item of that name, then any element of
    /// that name; "#Id" is an automation id.
    /// </summary>
    public static IReadOnlyList<Locator> SegmentLocators(string segment) => segment.StartsWith('#') && segment.Length > 1
        ? [new Locator(AutomationId: segment[1..])]
        : [new Locator(Name: segment, ControlType: "MenuItem"), new Locator(Name: segment)];
}
