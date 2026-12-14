using Glasstake.Direct;
using Xunit;

namespace Glasstake.Direct.Tests;

/// <summary>
/// M2, P18/P19: the stray copies of an open popup menu's items, and whether a click on a popup item was taken.
/// </summary>
public class PopupItemsTests
{
    //The app's main window, and its Entries popup below the menu bar (screen pixels).
    private static readonly Box Main = new(200, 100, 1000, 700);
    private static readonly Box Popup = new(230, 130, 264, 120);

    private static WalkedItem Item(string? name, Box screen, Box window, string? id = null, string type = "MenuItem") =>
        new(new ElementInfo(id, name, type, null, [], default, "KeePassXC"), screen, window);

    [Fact]
    public void A_copy_with_popup_relative_bounds_outside_its_window_is_dropped()
    {
        //F34: "New Entry…" in the popup at its screen place, and again at [0,0 264×23] (relative to the popup).
        var real = Item("New Entry…", new Box(233, 133, 258, 23), Popup, id: "actionEntryNew");
        var stray = Item("New Entry…", new Box(3, 3, 258, 23), Main, id: "actionEntryNew");

        Assert.Equal(new[] { 1 }, PopupItems.StrayCopies([real, stray], [Popup]));
    }

    [Fact]
    public void A_popup_relative_copy_inside_a_maximized_window_is_dropped_too()
    {
        var maximized = new Box(0, 0, 1920, 1040);
        var real = Item("New Entry…", new Box(233, 133, 258, 23), Popup);
        var stray = Item("New Entry…", new Box(3, 3, 258, 23), maximized);

        Assert.Equal(new[] { 1 }, PopupItems.StrayCopies([real, stray], [Popup]));
    }

    [Fact]
    public void A_copy_listed_under_the_popup_but_outside_it_is_dropped()
    {
        var real = Item("Word wrap", new Box(233, 160, 258, 23), Popup, id: "Item 44022");
        var stray = Item("Word wrap", new Box(3, 30, 258, 23), Popup, id: "Item 44022");

        Assert.Equal(new[] { 0 }, PopupItems.StrayCopies([stray, real], [Popup]));
    }

    [Fact]
    public void The_win32_proxy_copy_under_the_opening_item_stays()
    {
        //Same item under the menu bar item that opened it, with real bounds (inside the popup): not a stray copy.
        var underItem = Item("Options…", new Box(233, 133, 258, 23), Main, id: "Item 101");
        var inPopup = Item("Options…", new Box(233, 133, 258, 23), Popup, id: "Item 101");

        Assert.Empty(PopupItems.StrayCopies([underItem, inPopup], [Popup]));
    }

    [Fact]
    public void A_menu_bar_item_named_like_an_item_of_the_open_menu_stays()
    {
        var bar = Item("Help", new Box(400, 105, 40, 20), Main);
        var inPopup = Item("Help", new Box(233, 133, 258, 23), Popup);

        Assert.Empty(PopupItems.StrayCopies([bar, inPopup], [Popup]));
    }

    [Fact]
    public void Nothing_is_dropped_without_an_open_popup_or_without_a_twin_in_it()
    {
        var odd = Item("New Entry…", new Box(3, 3, 258, 23), Main);

        Assert.Empty(PopupItems.StrayCopies([odd], []));
        Assert.Empty(PopupItems.StrayCopies([odd, Item("Delete", new Box(233, 133, 258, 23), Popup)], [Popup]));
        //Other control types are never touched.
        Assert.Empty(PopupItems.StrayCopies([Item("New Entry…", new Box(3, 3, 20, 20), Main, type: "Button"), Item("New Entry…", new Box(233, 133, 258, 23), Popup)], [Popup]));
    }

    [Fact]
    public void Nameless_items_without_an_id_are_not_twins()
    {
        Assert.Empty(PopupItems.StrayCopies([Item(null, new Box(3, 3, 258, 5), Main), Item(null, new Box(233, 140, 258, 5), Popup)], [Popup]));
    }

    [Fact]
    public void After_the_drop_the_matcher_picks_the_item_in_the_popup_also_by_automation_id()
    {
        var realInfo = new ElementInfo("actionEntryNew", "New Entry…", "MenuItem", null, ["Menu#:Entries"], new Box(3, 3, 258, 23), "KeePassXC");
        var strayInfo = realInfo with { Path = ["MenuBar#menubar:", "MenuItem#:Entries"], Bounds = new Box(-197, -97, 258, 23) };
        var items = new[] { new WalkedItem(strayInfo, new Box(3, 3, 258, 23), Main), new WalkedItem(realInfo, new Box(233, 133, 258, 23), Popup) };

        var stray = PopupItems.StrayCopies(items, [Popup]);
        var kept = items.Where((_, i) => !stray.Contains(i)).Select(s => s.Info).ToList();

        Assert.Same(realInfo, LocatorMatcher.Best(new Locator("actionEntryNew", ControlType: "MenuItem"), kept)!.Element);
    }

    [Theory]
    [InlineData(false, false, false, true)]
    [InlineData(true, true, false, true)]
    [InlineData(true, false, true, true)]
    [InlineData(true, false, false, false)]
    public void A_click_on_a_popup_item_counts_when_the_popup_closed_or_something_else_changed(bool popupShown, bool foregroundChanged, bool newWindow, bool happened)
    {
        Assert.Equal(happened, PopupItems.ActionHappened(popupShown, foregroundChanged, newWindow));
    }

    [Fact]
    public void Boxes_compare_with_a_little_slack()
    {
        Assert.True(PopupItems.Inside(new Box(228, 128, 268, 124), Popup));
        Assert.False(PopupItems.Inside(new Box(3, 3, 258, 23), Popup));
        Assert.False(PopupItems.Inside(new Box(3, 3, 1, 1), default));
        Assert.True(PopupItems.IsShiftedBy(new Box(3, 3, 258, 23), new Box(233, 133, 258, 23), Popup));
        Assert.False(PopupItems.IsShiftedBy(new Box(233, 133, 258, 23), new Box(233, 133, 258, 23), Popup));
    }
}
