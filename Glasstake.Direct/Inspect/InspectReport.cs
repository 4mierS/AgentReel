using System.Globalization;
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
    /// Element masks suggested for values that look like they change between runs or machines (clocks, dates,
    /// measurements, CPU and OS lines), for the author to confirm. Null when not asked for; empty when none were found.
    /// Computed over all walked elements, not only those within <see cref="Depth"/>.
    /// </summary>
    public IReadOnlyList<MaskSuggestion>? Masks { get; init; }

    /// <summary>
    /// Set when windows of the app are excluded from screen capture (<see cref="Capture.CaptureExclusion"/>).
    /// </summary>
    public string? CaptureNote { get; init; }

    /// <summary>
    /// How the inspector started the app (<see cref="InspectLaunch"/>); null when it attached to a running one.
    /// </summary>
    public string? Launch { get; init; }

    /// <summary>
    /// The popup windows (<c>#32768</c>, <c>QWindowPopup</c>) seen during the walk and the stray copies of their items
    /// dropped or kept (<see cref="InspectPopups"/>, docs/dogfood.md P30); null when there was nothing to say.
    /// </summary>
    public IReadOnlyList<string>? Popups { get; init; }
}

/// <summary>
/// Builds an <see cref="InspectReport"/> from the walked elements and suggests locators. Pure, so the rules are
/// testable without a desktop.
/// </summary>
public static partial class Inspector
{
    /// <summary>
    /// Digits only ("3") or "Item 3" on list, tab, tree and data items: often the row's position, so a new row above
    /// it gives the id to another element.
    /// </summary>
    [GeneratedRegex(@"^(Item\s*)?\d+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PositionalId();

    /// <summary>
    /// True when the id may be only a position, judged without the element's neighbours: Win32 menu ids in the
    /// proxy's shape ("Item 3", "Separator 2"; <see cref="LocatorMatcher.LooksLikeWin32MenuId"/>) and numbered list,
    /// tab, tree and data items. Menu ids of other frameworks (WPF, WinForms) are the app's own. With the walk at hand,
    /// <see cref="IsPositionalId(ElementInfo, IReadOnlyList{ElementInfo})"/> tells a command id from a position.
    /// </summary>
    public static bool IsPositionalId(string? id, string controlType) =>
        id != null && (controlType == "MenuItem"
            ? LocatorMatcher.LooksLikeWin32MenuId(id)
            : controlType is "ListItem" or "TabItem" or "TreeItem" or "DataItem" && PositionalId().IsMatch(id));

    /// <summary>
    /// Whether <paramref name="element"/>'s automation id is only a position, using the rule U1 found for the Win32
    /// menu proxy (dogfood P5, P12): an item that opens a submenu (every menu bar item, "Recent files") gets
    /// "Item " + its 1-based position, a command item "Item " + the app's command id (Notepad++'s Word wrap is
    /// "Item 44022"), separators "Separator " + their position. An "Item n" whose n is larger than the number of
    /// entries in its menu (its siblings in the walk: same window, same path) cannot be a position, so it is a
    /// command id and may be suggested. A small n stays positional: a command id that small cannot be told from a
    /// position, and the name is the safe choice.
    /// </summary>
    public static bool IsPositionalId(ElementInfo element, IReadOnlyList<ElementInfo> all)
    {
        if (!IsPositionalId(element.AutomationId, element.ControlType))
            return false;

        if (element.ControlType != "MenuItem" || !element.AutomationId!.StartsWith("Item ", StringComparison.Ordinal))
            return true;

        if (!long.TryParse(element.AutomationId.AsSpan(5), NumberStyles.None, CultureInfo.InvariantCulture, out var number))
            return false;

        var entries = all.Count(c => c.WindowTitle == element.WindowTitle && c.Path.SequenceEqual(element.Path) &&
                                     (c.ControlType is "MenuItem" or "Separator" || LocatorMatcher.LooksLikeWin32MenuId(c.AutomationId)));

        return number <= Math.Max(1, entries);
    }

    /// <summary>
    /// The report of <paramref name="elements"/> as walked by <see cref="Uia.Elements"/> (windows in their order, the
    /// main window first). <paramref name="depth"/> limits the levels below each window; null shows all.
    /// </summary>
    public static InspectReport Build(int processId, string? processName, IReadOnlyList<InspectedElement> elements, IReadOnlyList<string>? clicked = null, int? depth = null, bool masks = false)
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

        return new InspectReport(processId, processName, windows, clicked ?? [], elements.Count, depth, elements.Count >= Uia.MaxElements, entries)
        {
            Masks = masks ? MaskSuggestions.Suggest(infos, main) : null
        };
    }

    /// <summary>
    /// A saved report (<c>glasstake inspect --json</c>) built again from its elements, with today's rules for locators
    /// and notes, and with mask suggestions when <paramref name="masks"/> is set: no app needs to run. The report must
    /// list the whole tree (no depth limit), since uniqueness is judged over all elements.
    /// </summary>
    public static InspectReport Rebuild(InspectReport saved, bool masks = false)
    {
        if (saved.Depth != null)
            throw new ArgumentException($"The report was written with a depth limit ({saved.Depth}); inspect the app again without --depth.");

        var elements = saved.Elements
            .Select(s => new InspectedElement(new ElementInfo(s.AutomationId, s.Name, s.ControlType, s.ClassName, s.Path ?? [], s.Bounds, s.Window ?? ""), s.Enabled, s.Offscreen))
            .ToList();

        return Build(saved.ProcessId, saved.ProcessName, elements, saved.Clicked ?? [], null, masks) with { Total = saved.Total, Truncated = saved.Truncated, CaptureNote = saved.CaptureNote, Launch = saved.Launch, Popups = saved.Popups };
    }

    /// <summary>
    /// The locator an author would write for <paramref name="element"/>, as plain as it can be while
    /// <see cref="LocatorMatcher.Best"/> still picks this element among <paramref name="all"/>: the automation id
    /// when the app sets a unique, non-positional one, else name and control type, else only the control type (found
    /// when it is the only one of its type in the window). The window is named for elements outside the main window
    /// (dialogs), then the class when that is what tells it apart. Finds is false when no such locator picks it.
    /// </summary>
    public static (Locator Locator, bool Finds) Suggest(ElementInfo element, IReadOnlyList<ElementInfo> all, string? mainWindow = null) =>
        Suggest(element, all, mainWindow, useName: true);

    /// <summary>
    /// <see cref="Suggest(ElementInfo, IReadOnlyList{ElementInfo}, string?)"/>, optionally without the name: an
    /// element mask must not name the value it hides, which changes (<see cref="MaskSuggestions"/>).
    /// </summary>
    internal static (Locator Locator, bool Finds) Suggest(ElementInfo element, IReadOnlyList<ElementInfo> all, string? mainWindow, bool useName)
    {
        mainWindow ??= MainWindow(all);

        var window = element.WindowTitle != mainWindow && !string.IsNullOrEmpty(element.WindowTitle) ? element.WindowTitle : null;
        var sameWindow = all.Where(w => w.WindowTitle == element.WindowTitle).ToList();

        var useId = element.AutomationId != null && !IsPositionalId(element, sameWindow) &&
                    sameWindow.Count(c => c.AutomationId == element.AutomationId) == 1;

        var basic = useId ? new Locator(element.AutomationId, ControlType: element.ControlType, Window: window)
            : useName && element.Name != null ? new Locator(Name: element.Name, ControlType: element.ControlType, Window: window)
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

        if (IsPositionalId(info, sameWindow))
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
