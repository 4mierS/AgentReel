namespace Glasstake.Direct;

/// <summary>
/// Rules for clicks on list, tab and tree items that a UI Automation pattern selects (docs/dogfood.md F45, P25). Pure,
/// so they are tested without a desktop.
/// </summary>
/// <remarks>
/// The Win32 list box proxy selects an item by <c>SelectionItem.Select</c> (<c>LB_SETCURSEL</c>), which does not send
/// the list's change notification (<c>LBN_SELCHANGE</c>) to its owner. A dialog that switches its page on that
/// notification (Notepad++ Preferences) keeps showing the old page although the item reports selected. A user's
/// click sends the notification, so when nothing in the window changed after the pattern call, the player clicks the
/// item with the mouse.
/// </remarks>
public static class ItemClicks
{
    /// <summary>
    /// How long a pattern click on an item may take to change the window before it counts as not taken.
    /// </summary>
    public const int WaitMs = 1000;

    /// <summary>
    /// True for an element whose pattern click is checked: an item that selects something (list, tab, tree, data
    /// grid row), clicked by Invoke or SelectionItem, that was not selected before. Expand and Toggle are not checked:
    /// a second click there would undo the first.
    /// </summary>
    public static bool NeedsCheck(string? controlType, string? way, bool wasSelected) =>
        !wasSelected &&
        way is ClickWays.Invoke or ClickWays.Select &&
        controlType is "ListItem" or "TabItem" or "TreeItem" or "DataItem";

    /// <summary>
    /// True when the window's content differs: a child window was shown or hidden, or an element appeared, went, was
    /// renamed, enabled or disabled (compared as multisets, so a second element with the same text counts).
    /// </summary>
    public static bool ContentChanged(IReadOnlyCollection<string> before, IReadOnlyCollection<string> after)
    {
        if (before.Count != after.Count)
            return true;

        var counts = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (var entry in before)
            counts[entry] = counts.GetValueOrDefault(entry) + 1;

        foreach (var entry in after)
        {
            if (!counts.TryGetValue(entry, out var count) || count == 0)
                return true;

            counts[entry] = count - 1;
        }

        return false;
    }

    /// <summary>
    /// One element of the window's content for <see cref="ContentChanged"/>.
    /// </summary>
    public static string Entry(string? controlType, string? name, string? automationId, bool enabled, bool offscreen) =>
        $"{controlType}|{automationId}|{name}|{(enabled ? "on" : "off")}|{(offscreen ? "hidden" : "shown")}";
}

/// <summary>
/// The ways a click is done, as reported in a step result's <c>via</c>.
/// </summary>
public static class ClickWays
{
    public const string Invoke = "Invoke";
    public const string Expand = "Expand";
    public const string Collapse = "Collapse";
    public const string Toggle = "Toggle";
    public const string Select = "SelectionItem";
    public const string Mouse = "mouse";
    public const string PostedClick = "posted BM_CLICK";
    public const string Picture = "mouse (found by its picture)";

    /// <summary>
    /// A pattern click followed by the guarded mouse click, because the pattern call changed nothing.
    /// </summary>
    public static string ThenMouse(string way, string why) => $"{way}, then {Mouse} ({why})";
}
