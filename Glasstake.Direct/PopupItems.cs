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
    /// MenuItem whose bounds are relative to the popup (<c>[0,0 264×23]</c>), so it lies outside the popup (F34). Both
    /// have the same name and automation id, so a locator by automation id hit either, and a click on the stray copy
    /// does nothing (maybe F36).
    /// A MenuItem is a stray copy when all of these hold:
    /// <list type="bullet">
    /// <item>it lies inside no open popup;</item>
    /// <item>a twin (same name and automation id, not both empty) lies inside an open popup;</item>
    /// <item>it lies outside the window it was walked under, or its box is the twin's box moved by the popup's origin
    /// (popup-relative bounds).</item>
    /// </list>
    /// So a menu bar item named like an item of the open menu ("Help" › "Help") stays, and the copies the Win32 menu
    /// proxy lists under the item that opened the menu (real bounds, inside the popup) stay too.
    /// </remarks>
    /// <param name="items">The walked elements.</param>
    /// <param name="popups">The screen boxes of the open popup menu windows.</param>
    public static IReadOnlySet<int> StrayCopies(IReadOnlyList<WalkedItem> items, IReadOnlyList<Box> popups)
    {
        var stray = new HashSet<int>();

        if (popups.Count == 0)
            return stray;

        //The items inside an open popup, by identity, with the popup they are in.
        var inPopup = new List<(WalkedItem Item, Box Popup)>();

        foreach (var item in items)
        {
            if (!IsMenuItem(item) || item.Screen.IsEmpty || !HasIdentity(item.Info))
                continue;

            foreach (var popup in popups)
            {
                if (Inside(item.Screen, popup))
                {
                    inPopup.Add((item, popup));
                    break;
                }
            }
        }

        if (inPopup.Count == 0)
            return stray;

        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];

            if (!IsMenuItem(item) || popups.Any(a => !item.Screen.IsEmpty && Inside(item.Screen, a)))
                continue;

            foreach (var (twin, popup) in inPopup)
            {
                if (!SameIdentity(item.Info, twin.Info))
                    continue;

                if (item.Screen.IsEmpty || !Inside(item.Screen, item.Window) || IsShiftedBy(item.Screen, twin.Screen, popup))
                {
                    stray.Add(i);
                    break;
                }
            }
        }

        return stray;
    }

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
