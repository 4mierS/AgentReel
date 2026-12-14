using Glasstake.Direct;
using Xunit;

namespace Glasstake.Direct.Tests;

/// <summary>
/// M3, P27: the stray copies of a Qt <c>QMenu</c>'s items (KeePassXC's Entries popup, docs/dogfood.md F54). D5's
/// inspect dump: the real "New Entry…" at <c>[62,26 264×23]</c>, the copy under the status bar at
/// <c>[0,0 264×23]</c> (both relative to the window they were walked under). M2's rule kept the copy.
/// </summary>
public class QtPopupCopiesTests
{
    //KeePassXC's main window, and its Entries popup below the menu bar (screen pixels): a 264 px wide item at
    //[62,26] of the main window, in a QMenu window with a 4 px frame and a few pixels of drop shadow around it.
    private static readonly Box Main = new(300, 200, 1000, 700);
    private static readonly Box RealItem = new(Main.X + 62, Main.Y + 26, 264, 23);
    private static readonly Box PopupWindow = new(RealItem.X - 8, RealItem.Y - 8, 264 + 16, 300);
    private static readonly Box PopupClient = new(RealItem.X - 4, RealItem.Y - 4, 264 + 8, 292);

    private static WalkedItem Item(Box screen, Box window, Box relative, string? id = "actionEntryNew") =>
        new(new ElementInfo(id, "New Entry…", "MenuItem", null, [], relative, "KeePassXC"), screen, window);

    [Fact]
    public void The_copy_at_the_main_windows_corner_is_dropped_when_the_popup_element_reports_the_main_windows_box()
    {
        //D5's numbers: the popup's UIA element reports the main window's box (so the real item is [62,26] relative to
        //it), and the copy is [0,0] relative to the main window. By the element's box the copy lay "inside the popup".
        var popupElement = Main;
        var real = Item(RealItem, popupElement, new Box(62, 26, 264, 23));
        var copy = Item(new Box(Main.X, Main.Y, 264, 23), Main, new Box(0, 0, 264, 23));

        //M2's rule, given the element's box: kept.
        Assert.Empty(PopupItems.StrayCopies([real, copy], [popupElement]));

        //With the popup's Win32 window box: dropped.
        var popup = new OpenPopup(PopupWindow, PopupClient, popupElement);
        Assert.Equal(new[] { 1 }, PopupItems.StrayCopies([real, copy], [popup]));
        Assert.Empty(PopupItems.KeptCopies([real, copy], [popup]));
    }

    [Theory]
    [InlineData("window")]
    [InlineData("client")]
    [InlineData("element")]
    [InlineData("own")]
    public void A_copy_relative_to_any_of_the_popups_origins_is_dropped(string origin)
    {
        var element = new Box(PopupWindow.X + 8, PopupWindow.Y + 8, 264, 284);
        var popup = new OpenPopup(PopupWindow, PopupClient, element);
        var corner = origin switch
        {
            "window" => PopupWindow,
            "client" => PopupClient,
            "element" => element,
            _ => RealItem
        };

        var at = new Box(RealItem.X - corner.X, RealItem.Y - corner.Y, 264, 23);
        var real = Item(RealItem, PopupWindow, new Box(RealItem.X - element.X, RealItem.Y - element.Y, 264, 23));

        //In screen pixels (a maximized main window at 0,0, so the copy is inside it)…
        var maximized = new Box(0, 0, 1920, 1040);
        Assert.Equal(new[] { 1 }, PopupItems.StrayCopies([real, Item(at, maximized, at)], [popup]));

        //…and relative to a main window elsewhere.
        var copy = Item(new Box(Main.X + at.X, Main.Y + at.Y, 264, 23), Main, at);
        Assert.Equal(new[] { 1 }, PopupItems.StrayCopies([real, copy], [popup]));
    }

    [Fact]
    public void An_item_of_the_main_window_with_another_size_stays_and_is_reported()
    {
        //Same name and id, outside the popup, inside its window, but not the twin's size: not a copy by the rule.
        var popup = new OpenPopup(PopupWindow, PopupClient, Main);
        var real = Item(RealItem, Main, new Box(62, 26, 264, 23));
        var toolbar = Item(new Box(Main.X + 40, Main.Y + 60, 32, 32), Main, new Box(40, 60, 32, 32));

        Assert.Empty(PopupItems.StrayCopies([real, toolbar], [popup]));

        var line = Assert.Single(PopupItems.KeptCopies([real, toolbar], [popup]));
        Assert.Contains("MenuItem \"New Entry…\" #actionEntryNew kept outside the open popup", line);
        Assert.Contains("copy [340,260 32×32] (relative [40,60 32×32], its window [300,200 1000×700])", line);
        Assert.Contains($"popup window [{PopupWindow.X},{PopupWindow.Y} 280×300]", line);
        Assert.Contains("element [300,200 1000×700]", line);
    }

    [Fact]
    public void The_real_item_is_told_by_the_popups_window_box_not_by_its_element()
    {
        //The element's box (the main window) contains everything; the window box only the popup's items. An item of
        //the main window with the twin's size but at another place stays.
        var popup = new OpenPopup(PopupWindow, default, Main);
        var real = Item(RealItem, Main, new Box(62, 26, 264, 23));
        var elsewhere = Item(new Box(Main.X + 500, Main.Y + 300, 264, 23), Main, new Box(500, 300, 264, 23));

        Assert.Empty(PopupItems.StrayCopies([real, elsewhere], [popup]));
        Assert.Single(PopupItems.KeptCopies([real, elsewhere], [popup]));
    }

    [Fact]
    public void Why_a_copy_is_stray_is_named()
    {
        var popup = new OpenPopup(PopupWindow, PopupClient, Main);
        var real = Item(RealItem, Main, new Box(62, 26, 264, 23));

        Assert.Equal("at the item's box less the item's own corner, relative to its window",
            PopupItems.StrayPlace(Item(new Box(Main.X, Main.Y, 264, 23), Main, new Box(0, 0, 264, 23)), real, popup));
        Assert.Equal("outside its window", PopupItems.StrayPlace(Item(new Box(-500, -500, 264, 23), Main, default), real, popup));
        Assert.Null(PopupItems.StrayPlace(Item(new Box(Main.X + 500, Main.Y + 300, 264, 23), Main, new Box(500, 300, 264, 23)), real, popup));
    }
}
