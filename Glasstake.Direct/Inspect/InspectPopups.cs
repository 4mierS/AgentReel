using System.Windows;
using System.Windows.Automation;

namespace Glasstake.Direct.Inspect;

/// <summary>
/// A top-level popup window (<c>#32768</c>, <c>QWindowPopup</c>) that Win32 shows while inspect walks the app.
/// </summary>
/// <param name="Ours">The window belongs to the app's process family.</param>
/// <param name="Window">Its Win32 window box (GetWindowRect), screen pixels.</param>
/// <param name="Client">Its Win32 client area, screen pixels.</param>
/// <param name="Walked">Elements the walk found under it as a top-level window; 0 when UI Automation's walk did not
/// take it as one (its items were then found under another window, if at all).</param>
public sealed record SeenPopup(string ClassName, int ProcessId, bool Ours, Box Window, Box Client, int Walked);

/// <summary>
/// The popup windows inspect sees, and the stray copies of their items it drops (docs/dogfood.md F61, P30). In D6's
/// dumps both copies of every open popup's items (KeePassXC's QMenus, the Win32 menus of Notepad++ and 7-Zip) carried
/// the main window's title and no copy was dropped or logged: the walk did not recognise the popup. So inspect takes
/// the popup windows from Win32, says which it sees, and drops copies by <see cref="PopupItems.SameWindowCopies"/>.
/// The player keeps its own rule (<see cref="Uia.Elements"/>).
/// </summary>
public static class InspectPopups
{
    /// <summary>
    /// One line per popup window for the report and the log. Pure.
    /// </summary>
    public static string Describe(SeenPopup popup) =>
        $"{(popup.ClassName.Length == 0 ? "(no class)" : popup.ClassName)} pid {popup.ProcessId}{(popup.Ours ? "" : " (another program)")} " +
        $"window {Text(popup.Window)} client {Text(popup.Client)}, " +
        (popup.Walked > 0 ? $"walked as a top-level window ({popup.Walked} elements)" : "not walked as a top-level window");

    /// <summary>
    /// The report's lines on popup windows and copies (pure): each popup seen, the copies dropped and the copies kept
    /// with a twin in a popup. "None open" only when a click path was played (a menu was likely meant to be open).
    /// </summary>
    public static IReadOnlyList<string> Notes(IReadOnlyList<SeenPopup> seen, IReadOnlyList<WalkedItem> items, bool clicked, out IReadOnlySet<int> dropped)
    {
        var popups = seen.Where(w => w.Ours && !w.Window.IsEmpty).Select(s => new OpenPopup(s.Window, s.Client)).ToList();
        dropped = PopupItems.SameWindowCopies(items, popups);

        var notes = new List<string>();

        if (seen.Count == 0 && clicked)
            notes.Add("No popup window (#32768, QWindowPopup) is open.");

        notes.AddRange(seen.Select(s => "Popup window: " + Describe(s)));

        if (dropped.Count > 0)
        {
            var names = dropped.Order().Select(s => items[s].Info.Name ?? items[s].Info.AutomationId ?? "").Distinct().Take(3).Select(s => $"\"{s}\"");
            notes.Add($"Dropped {dropped.Count} stray cop{(dropped.Count == 1 ? "y" : "ies")} of popup items found again outside the popup ({string.Join(", ", names)}{(dropped.Count > 3 ? ", …" : "")}).");
        }

        notes.AddRange(PopupItems.KeptSameWindowCopies(items, popups));
        return notes;
    }

    /// <summary>
    /// The popup windows on screen now (Win32, visible, any process), with how many of <paramref name="elements"/> were
    /// walked under each.
    /// </summary>
    internal static List<SeenPopup> Seen(Uia uia, IReadOnlyList<LiveElement> elements)
    {
        var walked = new Dictionary<IntPtr, int>();

        foreach (var top in elements.Select(s => s.TopWindow).Distinct(ReferenceEqualityComparer.Instance).Cast<AutomationElement>())
        {
            try
            {
                var hwnd = new IntPtr(top.Current.NativeWindowHandle);
                walked[hwnd] = elements.Count(c => ReferenceEquals(c.TopWindow, top));
            }
            catch (ElementNotAvailableException)
            {
                //Closed meanwhile.
            }
        }

        var seen = new List<SeenPopup>();

        foreach (var hwnd in Native.TopLevelWindows(null))
        {
            var className = Native.ClassOf(hwnd);

            if (!PopupWindows.IsPopupClass(className))
                continue;

            var process = Native.ProcessIdOf(hwnd);
            seen.Add(new SeenPopup(className, process, uia.Owns(process), Native.WindowBox(hwnd), Native.ClientBox(hwnd), walked.GetValueOrDefault(hwnd)));
        }

        return seen;
    }

    /// <summary>
    /// The walked elements in screen pixels, with the box of the window each was walked under.
    /// </summary>
    internal static List<WalkedItem> Walked(IReadOnlyList<LiveElement> elements)
    {
        var windows = new Dictionary<AutomationElement, Box>(ReferenceEqualityComparer.Instance);

        foreach (var top in elements.Select(s => s.TopWindow).Distinct(ReferenceEqualityComparer.Instance).Cast<AutomationElement>())
        {
            try
            {
                windows[top] = ScreenBox(top.Current.BoundingRectangle);
            }
            catch (ElementNotAvailableException)
            {
                windows[top] = default;
            }
        }

        return elements.Select(s =>
        {
            var window = windows[s.TopWindow];
            var bounds = s.Info.Bounds;
            return new WalkedItem(s.Info, bounds.IsEmpty ? default : bounds with { X = bounds.X + window.X, Y = bounds.Y + window.Y }, window);
        }).ToList();
    }

    /// <summary>
    /// Drops the stray popup copies from <paramref name="elements"/> and returns the report's popup lines, which also go
    /// to stderr (stdout is the MCP protocol or the CLI's report).
    /// </summary>
    internal static List<LiveElement> Apply(Uia uia, List<LiveElement> elements, bool clicked, out IReadOnlyList<string> notes)
    {
        var seen = Seen(uia, elements);
        var walked = seen.Count == 0 ? new List<WalkedItem>() : Walked(elements);
        notes = Notes(seen, walked, clicked, out var dropped);

        foreach (var line in notes)
        {
            try
            {
                Console.Error.WriteLine("glasstake: inspect: " + line);
            }
            catch (System.IO.IOException)
            {
                //No stderr.
            }
        }

        return dropped.Count == 0 ? elements : elements.Where((_, i) => !dropped.Contains(i)).ToList();
    }

    private static Box ScreenBox(Rect rect) =>
        rect.IsEmpty || double.IsInfinity(rect.Width) ? default : new Box((int)Math.Round(rect.X), (int)Math.Round(rect.Y), (int)Math.Round(rect.Width), (int)Math.Round(rect.Height));

    private static string Text(Box box) => box.IsEmpty ? "[none]" : $"[{box.X},{box.Y} {box.Width}×{box.Height}]";
}
