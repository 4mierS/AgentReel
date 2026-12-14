namespace Glasstake.Direct;

/// <summary>
/// An element of the walk with its place on the screen: <paramref name="Screen"/> is the element's own box,
/// <paramref name="Window"/> the box of the top-level window it was walked under (both in screen pixels).
/// </summary>
public sealed record WalkedItem(ElementInfo Info, Box Screen, Box Window);

/// <summary>
/// Rules for the items of an open popup menu (docs/dogfood.md F34, F36; P18, P19). Pure, so they are tested without a
/// desktop.
/// </summary>
public static class PopupItems
{
    /// <summary>
    /// Pixels of slack when a box is compared with another (rounding, DPI).
    /// </summary>
    public const int Tolerance = 4;

    /// <summary>
    /// The indexes of the stray copies among <paramref name="items"/>, to be dropped from the walk.
    /// </summary>
    /// <remarks>
    /// While a popup menu is open, UI Automation lists its items twice in Win32 (<c>#32768</c>, Notepad++) and Qt
    /// (<c>QMenu</c>, KeePassXC) apps: once in the popup with their real screen bounds, and once more as a stray
    /// MenuItem with bounds relative to something else (<c>[0,0 264×23]</c>), so it lies outside the popup (F34, F54).
    /// Both have the same name and automation id, so a locator by automation id hit either, and a click on the stray
    /// copy does nothing (maybe F36).
    /// A MenuItem is a stray copy when all of these hold:
    /// <list type="bullet">
    /// <item>it lies inside no open popup (the popup's Win32 window box when known: Qt's popup element in UIA can report
    /// another box, F54);</item>
    /// <item>a twin (same name and automation id, not both empty) lies inside an open popup;</item>
    /// <item>it lies outside the window it was walked under, or it has the twin's size and lies where the twin's box
    /// lands when one of the popup's origins (window, client area, UIA element, the twin's own corner) is taken off,
    /// in screen pixels or relative to its own window (<see cref="StrayPlace"/>).</item>
    /// </list>
    /// So a menu bar item named like an item of the open menu ("Help" › "Help") stays, and the copies the Win32 menu
    /// proxy lists under the item that opened the menu (real bounds, inside the popup) stay too.
    /// </remarks>
    /// <param name="items">The walked elements.</param>
    /// <param name="popups">The open popup menu windows.</param>
    public static IReadOnlySet<int> StrayCopies(IReadOnlyList<WalkedItem> items, IReadOnlyList<OpenPopup> popups)
    {
        var stray = new HashSet<int>();

        foreach (var (index, twin, popup) in Candidates(items, popups))
        {
            if (StrayPlace(items[index], twin, popup) != null)
                stray.Add(index);
        }

        return stray;
    }

    /// <summary>
    /// The copies of popup items that <see cref="StrayCopies"/> keeps although a twin lies in an open popup, each with
    /// the boxes it was judged by, so a run's log shows why (docs/dogfood.md P27).
    /// </summary>
    public static IReadOnlyList<string> KeptCopies(IReadOnlyList<WalkedItem> items, IReadOnlyList<OpenPopup> popups)
    {
        var kept = new List<string>();
        var seen = new HashSet<int>();

        foreach (var (index, twin, popup) in Candidates(items, popups))
        {
            if (!seen.Add(index) || StrayPlace(items[index], twin, popup) != null)
                continue;

            var item = items[index];
            kept.Add($"MenuItem \"{item.Info.Name}\"{(item.Info.AutomationId is { Length: > 0 } id ? $" #{id}" : "")} kept outside the open popup: " +
                $"copy {Text(item.Screen)} (relative {Text(item.Info.Bounds)}, its window {Text(item.Window)}), " +
                $"twin {Text(twin.Screen)}, popup window {Text(popup.Bounds)}, client {Text(popup.Client)}, element {Text(popup.Element)}");
        }

        return kept;
    }

    /// <summary>
    /// Why <paramref name="item"/> is a stray copy of <paramref name="twin"/> in <paramref name="popup"/>, or null when
    /// it is not one (both have the same identity, the item lies in no popup).
    /// </summary>
    public static string? StrayPlace(WalkedItem item, WalkedItem twin, OpenPopup popup)
    {
        if (item.Screen.IsEmpty)
            return "no bounds";

        if (!Inside(item.Screen, item.Window))
            return "outside its window";

        if (!SameSize(item.Screen, twin.Screen))
            return null;

        foreach (var (origin, what) in popup.Origins.Prepend((new Box(twin.Screen.X, twin.Screen.Y, 0, 0), "the item's own corner")))
        {
            var shifted = new Box(twin.Screen.X - origin.X, twin.Screen.Y - origin.Y, twin.Screen.Width, twin.Screen.Height);

            if (SamePlace(item.Screen, shifted))
                return $"at the item's box less {what}";

            if (!item.Info.Bounds.IsEmpty && SamePlace(item.Info.Bounds, shifted))
                return $"at the item's box less {what}, relative to its window";
        }

        return null;
    }

    /// <summary>
    /// Each MenuItem outside every open popup with its twin inside one.
    /// </summary>
    private static IEnumerable<(int Index, WalkedItem Twin, OpenPopup Popup)> Candidates(IReadOnlyList<WalkedItem> items, IReadOnlyList<OpenPopup> popups)
    {
        if (popups.Count == 0)
            yield break;

        //The items inside an open popup, by identity, with the popup they are in.
        var inPopup = new List<(WalkedItem Item, OpenPopup Popup)>();

        foreach (var item in items)
        {
            if (!IsMenuItem(item) || item.Screen.IsEmpty || !HasIdentity(item.Info))
                continue;

            foreach (var popup in popups)
            {
                if (Inside(item.Screen, popup.Bounds))
                {
                    inPopup.Add((item, popup));
                    break;
                }
            }
        }

        if (inPopup.Count == 0)
            yield break;

        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];

            if (!IsMenuItem(item) || popups.Any(a => !item.Screen.IsEmpty && Inside(item.Screen, a.Bounds)))
                continue;

            foreach (var (twin, popup) in inPopup)
            {
                if (SameIdentity(item.Info, twin.Info))
                    yield return (i, twin, popup);
            }
        }
    }

    private static bool SameSize(Box a, Box b) => Math.Abs(a.Width - b.Width) <= Tolerance && Math.Abs(a.Height - b.Height) <= Tolerance;

    private static bool SamePlace(Box a, Box b) => Math.Abs(a.X - b.X) <= Tolerance && Math.Abs(a.Y - b.Y) <= Tolerance && SameSize(a, b);

    private static string Text(Box box) => box.IsEmpty ? "[none]" : $"[{box.X},{box.Y} {box.Width}×{box.Height}]";

    /// <summary>
    /// True when a click on a leaf item of an open popup menu did what it should: the popup closed, the foreground
    /// window changed, or the app opened a new window. Win32 and Qt close the menu before they run the item's command,
    /// so a popup that stays open with nothing else changed means the click was not taken (KeePassXC's New Entry…
    /// reports Invoke done and nothing happens, F36).
    /// </summary>
    public static bool ActionHappened(bool popupShown, bool foregroundChanged, bool newWindow) =>
        !popupShown || foregroundChanged || newWindow;

    /// <summary>
    /// True when <paramref name="inner"/> lies within <paramref name="outer"/> (with <see cref="Tolerance"/>).
    /// </summary>
    public static bool Inside(Box inner, Box outer) =>
        !outer.IsEmpty &&
        inner.X >= outer.X - Tolerance && inner.Y >= outer.Y - Tolerance &&
        inner.X + inner.Width <= outer.X + outer.Width + Tolerance && inner.Y + inner.Height <= outer.Y + outer.Height + Tolerance;

    /// <summary>
    /// True when <paramref name="box"/> is <paramref name="real"/> in coordinates relative to <paramref name="popup"/>.
    /// </summary>
    public static bool IsShiftedBy(Box box, Box real, Box popup) =>
        Math.Abs(box.X - (real.X - popup.X)) <= Tolerance && Math.Abs(box.Y - (real.Y - popup.Y)) <= Tolerance &&
        Math.Abs(box.Width - real.Width) <= Tolerance && Math.Abs(box.Height - real.Height) <= Tolerance;

    private static bool IsMenuItem(WalkedItem item) => string.Equals(item.Info.ControlType, "MenuItem", StringComparison.OrdinalIgnoreCase);

    private static bool HasIdentity(ElementInfo info) => !string.IsNullOrEmpty(info.Name) || !string.IsNullOrEmpty(info.AutomationId);

    private static bool SameIdentity(ElementInfo a, ElementInfo b) =>
        string.Equals(a.Name ?? "", b.Name ?? "", StringComparison.Ordinal) && string.Equals(a.AutomationId ?? "", b.AutomationId ?? "", StringComparison.Ordinal);
}

/// <summary>
/// An open popup menu window in screen pixels: <paramref name="Bounds"/> is the box its items lie in (the Win32 window
/// box when known, else the UIA element's), <paramref name="Client"/> its Win32 client area and
/// <paramref name="Element"/> the box its UIA element reports (Qt's can differ from the window, F54). Empty boxes are
/// unknown.
/// </summary>
public sealed record OpenPopup(Box Bounds, Box Client = default, Box Element = default)
{
    /// <summary>
    /// A popup known by one box only.
    /// </summary>
    public static implicit operator OpenPopup(Box bounds) => new(bounds);

    /// <summary>
    /// The corners a stray copy's bounds can be relative to.
    /// </summary>
    public IEnumerable<(Box Origin, string What)> Origins
    {
        get
        {
            yield return (Bounds, "the popup window's corner");

            if (!Client.IsEmpty)
                yield return (Client, "the popup's client corner");

            if (!Element.IsEmpty)
                yield return (Element, "the popup element's corner");
        }
    }
}
